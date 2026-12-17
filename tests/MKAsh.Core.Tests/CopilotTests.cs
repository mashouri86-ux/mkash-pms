using System.Globalization;
using System.Text.Json.Nodes;
using MKAsh.Core.Copilot;
using Xunit;

namespace MKAsh.Core.Tests;

/// <summary>
/// The Copilot (MCP) tools: the protocol, role scoping, and that every figure Copilot gets is the one the screens show
/// (checked against the dashboard's golden figures).
/// </summary>
public class CopilotTests
{
    private static readonly JsonObject Golden;
    private static readonly TamkeenSnapshot Snap;
    private static readonly List<JsonObject> SeedProjects;

    static CopilotTests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(root.FullName, "database", "seed"))) root = root.Parent!;
        var seed = JsonNode.Parse(File.ReadAllText(Path.Combine(root.FullName, "database", "seed", "portfolio.json")))!.AsObject();
        Golden = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "golden.json")))!.AsObject();
        SeedProjects = seed["projects"]!.AsArray().OfType<JsonObject>().Where(p => p["archived"]?.GetValue<bool>() != true).ToList();
        var kpiDefs = File.Exists(Path.Combine(root.FullName, "web", "data", "kpis.json"))
            ? JsonNode.Parse(File.ReadAllText(Path.Combine(root.FullName, "web", "data", "kpis.json")))!.AsObject()
            : JsonNode.Parse(File.ReadAllText(Path.Combine(root.FullName, "database", "seed", "kpis.json")))!.AsObject();
        Snap = new TamkeenSnapshot
        {
            Projects = SeedProjects,
            Plans = seed["plans"]!.AsArray().OfType<JsonObject>().ToList(),
            KpiDefinitions = kpiDefs,
            Today = DateOnly.Parse(Golden["today"]!.GetValue<string>(), CultureInfo.InvariantCulture),
            BaseUrl = "https://tamkeen.example",
        };
    }

    private static readonly Viewer Pmo = new("pmo@msdf.gov.qa", "pmo", true, new HashSet<string>());
    private static readonly Viewer Exec = new("exec@msdf.gov.qa", "executive", true, new HashSet<string>());

    private static JsonNode Rpc(string method, JsonObject? p = null, Viewer? v = null, int id = 1) =>
        McpServer.Handle(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = p ?? new JsonObject() },
            TamkeenTools.Definitions, (n, a) => TamkeenTools.Call(n, a, Snap, v ?? Pmo), TamkeenTools.Instructions)!;

    private static JsonObject Tool(string name, JsonObject? args = null, Viewer? v = null)
    {
        var r = Rpc("tools/call", new JsonObject { ["name"] = name, ["arguments"] = args ?? new JsonObject() }, v)["result"]!.AsObject();
        Assert.False(r["isError"]!.GetValue<bool>(), r["content"]![0]!["text"]!.GetValue<string>());
        return r["structuredContent"]!.AsObject();
    }

    private static string ToolError(string name, JsonObject? args, Viewer v)
    {
        var r = Rpc("tools/call", new JsonObject { ["name"] = name, ["arguments"] = args ?? new JsonObject() }, v)["result"]!.AsObject();
        Assert.True(r["isError"]!.GetValue<bool>());
        return r["content"]![0]!["text"]!.GetValue<string>();
    }

    [Fact]
    public void Initialize_lists_read_only_tools_and_ignores_notifications()
    {
        var init = Rpc("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18" })["result"]!;
        Assert.Equal("2025-06-18", init["protocolVersion"]!.GetValue<string>());
        Assert.NotNull(init["capabilities"]!["tools"]);
        var tools = Rpc("tools/list")["result"]!["tools"]!.AsArray();
        Assert.Equal(TamkeenTools.Definitions.Count, tools.Count);
        Assert.True(tools.All(t => t!["annotations"]!["readOnlyHint"]!.GetValue<bool>()));
        Assert.Null(McpServer.Handle(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, TamkeenTools.Definitions, (_, _) => new JsonObject(), ""));
        Assert.Equal(-32601, Rpc("resources/list")["error"]!["code"]!.GetValue<int>());
        Assert.Equal(-32602, Rpc("tools/call", new JsonObject { ["name"] = "nope" })["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public void Every_project_figure_matches_the_screens()
    {
        var res = Tool("tamkeen_search_projects", new JsonObject { ["limit"] = 100 });
        var golden = Golden["pct"]!.AsObject();
        Assert.Equal(golden.Count, res["found"]!.GetValue<int>());
        foreach (var p in res["projects"]!.AsArray())
        {
            var g = golden[p!["code"]!.GetValue<string>()]!;
            Assert.Equal(Math.Round(g["prog"]!.GetValue<double>(), 1), p["progress"]!.GetValue<double>());
            Assert.Equal(Math.Round(g["planned"]!.GetValue<double>(), 1), p["planned"]!.GetValue<double>());
            Assert.Equal(g["status"]!.GetValue<string>(), p["status"]!["code"]!.GetValue<string>());
        }
    }

    [Fact]
    public void Summary_counts_match_and_status_filter_works()
    {
        var golden = Golden["pct"]!.AsObject().Select(x => x.Value!["status"]!.GetValue<string>()).ToList();
        var sum = Tool("tamkeen_portfolio_summary");
        Assert.Equal(golden.Count, sum["total"]!["projects"]!.GetValue<int>());
        foreach (var st in golden.Distinct())
            Assert.Equal(golden.Count(x => x == st), sum["total"]!["statusCounts"]![st]!["count"]!.GetValue<int>());
        var delayed = Tool("tamkeen_search_projects", new JsonObject { ["status"] = "متأخر", ["limit"] = 100 });
        Assert.Equal(golden.Count(x => x == "delayed"), delayed["found"]!.GetValue<int>());
        var behind = Tool("tamkeen_search_projects", new JsonObject { ["status"] = "behind" });
        Assert.Equal(golden.Count(x => x is "delayed" or "atRisk"), behind["found"]!.GetValue<int>());
    }

    [Fact]
    public void A_project_manager_only_sees_their_projects()
    {
        var mine = SeedProjects.Take(2).Select(p => p["id"]!.GetValue<string>()).ToHashSet();
        var pm = new Viewer("pm@msdf.gov.qa", "pm", false, mine);
        Assert.Equal(2, Tool("tamkeen_search_projects", null, pm)["found"]!.GetValue<int>());
        var other = SeedProjects[5]["code"]!.GetValue<string>();
        Assert.Contains("No project", ToolError("tamkeen_get_project", new JsonObject { ["project"] = other }, pm));
        Assert.Contains("PMO and executives", ToolError("tamkeen_kpis", null, pm));
        var none = new Viewer("x@msdf.gov.qa", "none", false, new HashSet<string>());
        Assert.Contains("no role", ToolError("tamkeen_portfolio_summary", null, none));
    }

    [Fact]
    public void Executives_get_no_overdue_activities()
    {
        Assert.Contains("executives", ToolError("tamkeen_overdue_activities", null, Exec));
        var code = SeedProjects[0]["code"]!.GetValue<string>();
        var p = Tool("tamkeen_get_project", new JsonObject { ["project"] = code }, Exec);
        Assert.Null(p["overdueActivities"]);
        var pp = Tool("tamkeen_get_project", new JsonObject { ["project"] = code });
        Assert.NotNull(pp["overdueActivities"]);
        Assert.Equal("https://tamkeen.example/#project/" + Uri.EscapeDataString(code), pp["project"]!["link"]!.GetValue<string>());
    }

    [Fact]
    public void Kpi_delivery_matches_the_screens()
    {
        var res = Tool("tamkeen_kpis");
        var golden = Golden["kpi"]!.AsObject();
        Assert.Equal(golden.Count, res["count"]!.GetValue<int>());
        foreach (var k in res["kpis"]!.AsArray())
        {
            var g = golden[k!["code"]!.GetValue<string>()]!;
            Assert.Equal(g["n"]!.GetValue<int>(), k["linkedProjects"]!.GetValue<int>());
            if (g["n"]!.GetValue<int>() == 0) continue;
            Assert.Equal(Math.Round(g["prog"]!.GetValue<double>(), 1), k["deliveryProgress"]!.GetValue<double>());
            Assert.Equal(g["st"]!.GetValue<string>(), k["deliveryStatus"]!["code"]!.GetValue<string>());
        }
    }

    [Fact]
    public void Overdue_and_approvals_answer()
    {
        var od = Tool("tamkeen_overdue_activities", new JsonObject { ["limit"] = 5 });
        Assert.True(od["count"]!.GetValue<int>() > 0);
        Assert.True(od["activities"]!.AsArray().Count <= 5);
        Assert.Equal(0, Tool("tamkeen_pending_approvals")["count"]!.GetValue<int>());
    }
}
