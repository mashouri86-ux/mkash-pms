using System.Globalization;
using System.Text.Json.Nodes;
using MKAsh.Core.Domain;
using MKAsh.Core.Rules;

namespace MKAsh.Core.Copilot;

/// <summary>Who is asking, as the server decided it from their sign-in. Copilot only ever sees what this person sees in Tamkeen.</summary>
/// <param name="Role">pmo, executive, lead, pm or none.</param>
/// <param name="SeesAll">PMO, owners and executives see every project; leads and project managers only their own.</param>
/// <param name="ProjectIds">The projects a lead or project manager may see (their sector, their projects, delegations).</param>
public sealed record Viewer(string Email, string Role, bool SeesAll, IReadOnlySet<string> ProjectIds)
{
    /// <summary>Executives never see overdue-activity counts or states (same rule as the screens).</summary>
    public bool HideOverdue => Role == "executive";
    /// <summary>KPIs are for the PMO and executives (same as the KPIs page).</summary>
    public bool SeesKpis => Role is "pmo" or "executive";
}

/// <summary>The records the tools read, loaded by the server for one request.</summary>
public sealed class TamkeenSnapshot
{
    public IReadOnlyList<JsonObject> Projects { get; init; } = [];
    public IReadOnlyList<JsonObject> Plans { get; init; } = [];
    public IReadOnlyList<JsonObject> Risks { get; init; } = [];
    public IReadOnlyList<JsonObject> Milestones { get; init; } = [];
    public IReadOnlyList<JsonObject> Updates { get; init; } = [];
    public IReadOnlyList<JsonObject> Changes { get; init; } = [];
    public IReadOnlyList<JsonObject> Closures { get; init; } = [];
    public IReadOnlyList<JsonObject> Recovery { get; init; } = [];
    public IReadOnlyList<JsonObject> Kpis { get; init; } = [];
    /// <summary>web/data/kpis.json: the KPI list and which projects feed each KPI.</summary>
    public JsonObject? KpiDefinitions { get; init; }
    /// <summary>Today in Qatar.</summary>
    public DateOnly Today { get; init; }
    /// <summary>Tamkeen's public address, for "open in Tamkeen" links.</summary>
    public string BaseUrl { get; init; } = "";
}

/// <summary>
/// The read-only tools Tamkeen offers to Microsoft 365 Copilot (and any other MCP client).
/// Every figure comes from Tamkeen's own rules (MKAsh.Core), so Copilot's answers match the screens.
/// </summary>
public static class TamkeenTools
{
    public const string Instructions =
        "Tamkeen (تمكين) is the project management system of Qatar's Ministry of Social Development and Family. " +
        "Use these tools to answer questions about the ministry's strategic projects (NDS3 portfolio): progress against plan, status, " +
        "sector outcomes, national leads, approvals, overdue work and strategic KPIs. Every tool is read-only and answers only with what the " +
        "signed-in person may see. Quote the figures exactly as returned (progress and planned are percentages; variance is in points). " +
        "Reply in the user's language; project names come in Arabic (nameAr) and English (name). Statuses come with Arabic and English labels. " +
        "Include the project code and the Tamkeen link when you mention a project. Tamkeen can't be changed from here: updates, approvals and " +
        "change requests are made in Tamkeen itself.";

    private static JsonObject Schema(params (string Name, string Type, string Description)[] props)
    {
        var p = new JsonObject();
        foreach (var (n, t, d) in props) p[n] = new JsonObject { ["type"] = t, ["description"] = d };
        return new JsonObject { ["type"] = "object", ["properties"] = p, ["additionalProperties"] = false };
    }

    private const string SectorD = "Optional. Sector (القطاع), e.g. قطاع الأسرة. Part of the name is enough.";
    private const string OutcomeD = "Optional. Sector outcome (النتيجة القطاعية): its number (1–6) or part of its name.";
    private const string LeadD = "Optional. National lead / owner representative (القائد الوطني/ممثل الإدارة). Part of the name is enough.";
    private const string StatusD = "Optional. One of: notStarted, onTrack, atRisk, delayed, onHold, completed, closed. 'behind' means atRisk and delayed together.";

    public static readonly IReadOnlyList<McpTool> Definitions =
    [
        new("tamkeen_portfolio_summary", "Portfolio summary",
            "Overall delivery of the strategic projects the person can see: number of projects, average actual vs planned progress, variance, " +
            "count per status, and the same broken down by sector outcome and by sector, worst first. Use for 'how are we doing', " +
            "'which outcome is furthest behind', or a status overview. Optional filters narrow it to a sector, outcome or national lead.",
            Schema(("sector", "string", SectorD), ("outcome", "string", OutcomeD), ("lead", "string", LeadD))),
        new("tamkeen_search_projects", "Find projects",
            "Lists projects with their code, Arabic and English name, status, actual and planned progress, variance, sector, outcome, national lead, " +
            "project manager, dates and a link. Use to find a project or to list e.g. delayed projects in a sector. Sorted furthest behind plan first unless told otherwise.",
            Schema(("query", "string", "Optional. Words from the project code or name, or a project manager's or lead's name."),
                ("status", "string", StatusD), ("sector", "string", SectorD), ("outcome", "string", OutcomeD), ("lead", "string", LeadD),
                ("manager", "string", "Optional. Project manager (مدير المشروع). Part of the name is enough."),
                ("sort", "string", "Optional. variance (default, furthest behind first), progress, code or end."),
                ("limit", "integer", "Optional. How many to return (default 25, at most 100)."))),
        new("tamkeen_get_project", "Project details",
            "Full picture of one project: status and figures, dates, budget and actual spend, progress by work package, overdue and upcoming activities, " +
            "open risks, milestones, items waiting for approval, open change requests and the last update. Accepts the project code (e.g. 2.2.1), its id or part of its name.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["project"] = new JsonObject { ["type"] = "string", ["description"] = "Project code (e.g. 1.1.2), id, or part of the Arabic or English name." } },
                ["required"] = new JsonArray("project"),
                ["additionalProperties"] = false,
            }),
        new("tamkeen_pending_approvals", "Waiting for approval",
            "Items waiting for a decision in the projects the person can see: progress updates, change requests (with the step they are at), " +
            "closure requests and recovery plans, oldest first, with their age in working days (Sunday to Thursday). Use for 'what is waiting for my approval'.",
            Schema(("project", "string", "Optional. Limit to one project (code or name)."))),
        new("tamkeen_overdue_activities", "Overdue activities",
            "Activities whose planned end date has passed and that are not done, oldest first, with the project and how many days late. " +
            "Not available to executives (Tamkeen does not show them overdue activities).",
            Schema(("project", "string", "Optional. Limit to one project (code or name)."), ("sector", "string", SectorD), ("outcome", "string", OutcomeD),
                ("limit", "integer", "Optional. How many to return (default 30, at most 200)."))),
        new("tamkeen_kpis", "Strategic KPIs",
            "The KPIs and how the projects feeding them are delivering: delivery progress against plan and status, linked projects, " +
            "baseline, target, current value and latest yearly value. category is strategic (NDS3, default) or ministry. For the PMO and executives.",
            Schema(("category", "string", "Optional. strategic (default) or ministry."), ("outcome", "string", OutcomeD),
                ("query", "string", "Optional. Words from the KPI code or name."))),
    ];

    // ------------------------------------------------------------------ labels

    private static readonly Dictionary<string, (string Ar, string En)> StatusLabels = new()
    {
        ["notStarted"] = ("لم يبدأ بعد", "Not started yet"),
        ["onTrack"] = ("في المسار", "On track"),
        ["atRisk"] = ("معرض للخطر", "At risk"),
        ["delayed"] = ("متأخر", "Delayed"),
        ["onHold"] = ("متوقف مؤقتًا", "On hold"),
        ["completed"] = ("مكتمل", "Completed"),
        ["closed"] = ("مغلق", "Closed"),
        ["cancelled"] = ("ملغى", "Cancelled"),
    };
    private static readonly string[] StatusOrder = ["delayed", "atRisk", "onTrack", "notStarted", "onHold", "completed", "closed", "cancelled"];

    private static JsonObject StatusNode(string s) => new()
    {
        ["code"] = s,
        ["ar"] = StatusLabels.TryGetValue(s, out var l) ? l.Ar : s,
        ["en"] = StatusLabels.TryGetValue(s, out var l2) ? l2.En : s,
    };

    // ------------------------------------------------------------------ project facts

    private sealed class Proj
    {
        public required JsonObject Raw;
        public string Id = "", Code = "", NameAr = "", NameEn = "", Sector = "", Outcome = "", Initiative = "", Manager = "", Lead = "";
        public DateOnly? Start, End;
        public double Budget, Actual, Progress, Planned, Variance;
        public string Status = "onTrack";
        public List<JsonObject> Acts = [];
        public int ActivityCount;
    }

    private static string S(JsonObject? o, string k) => o?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : o?[k] is JsonValue v2 ? v2.ToString().Trim() : "";

    private static double N(JsonObject? o, string k)
    {
        if (o?[k] is not JsonValue v) return 0;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return p;
        return 0;
    }

    private static double? Nn(JsonObject? o, string k)
    {
        if (o?[k] is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return p;
        return null;
    }

    private static DateOnly? D(string s) =>
        s.Length >= 10 && DateOnly.TryParseExact(s[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static string Camel(ProjectStatus s) => char.ToLowerInvariant(s.ToString()[0]) + s.ToString()[1..];

    private static ActivityRow Row(JsonObject a) => new(S(a, "wp"), S(a, "t"), D(S(a, "ps")), D(S(a, "pe")),
        (int)Math.Round(N(a, "pr")),
        S(a, "st") switch { "done" => ActivityStatus.Done, "inProgress" => ActivityStatus.InProgress, _ => ActivityStatus.NotStarted });

    /// <summary>Every visible, non-archived project with its figures, computed by Tamkeen's rules (same as the screens' default view).</summary>
    private static List<Proj> Projects(TamkeenSnapshot s, Viewer v)
    {
        var plans = new Dictionary<string, JsonObject>();
        foreach (var pl in s.Plans)
        {
            var key = S(pl, "projectId").Length > 0 ? S(pl, "projectId") : S(pl, "id");
            if (key.Length > 0) plans[key] = pl;
        }
        var list = new List<Proj>();
        foreach (var raw in s.Projects)
        {
            if (raw["archived"] is JsonValue av && av.TryGetValue<bool>(out var archived) && archived) continue;
            var id = S(raw, "id");
            if (id.Length == 0 || (!v.SeesAll && !v.ProjectIds.Contains(id))) continue;
            var p = new Proj
            {
                Raw = raw, Id = id, Code = S(raw, "code"), NameAr = S(raw, "nameAr"), NameEn = S(raw, "name"),
                Sector = S(raw, "department"), Outcome = S(raw, "portfolio"), Initiative = S(raw, "initiative"),
                Manager = S(raw, "manager"), Lead = S(raw, "sponsor"), Start = D(S(raw, "start")), End = D(S(raw, "end")),
                Budget = N(raw, "budget"), Actual = N(raw, "actual"),
            };
            if (plans.TryGetValue(id, out var plan) && plan["acts"] is JsonArray acts)
                p.Acts = acts.OfType<JsonObject>().ToList();
            var stored = S(raw, "status");
            var ovr = stored switch
            {
                "onHold" => ProjectStatusOverride.OnHold, "completed" => ProjectStatusOverride.Completed,
                "closed" => ProjectStatusOverride.Closed, "cancelled" => ProjectStatusOverride.Cancelled, _ => ProjectStatusOverride.Auto,
            };
            var type = S(raw, "ptype") switch { "study" => ProjectType.Study, "policy" => ProjectType.Policy, "build" => ProjectType.Build, "program" => ProjectType.Program, _ => (ProjectType?)null };
            var row = new ProjectRow(p.NameAr.Length > 0 ? p.NameAr : p.NameEn, p.Start, p.End, (decimal)N(raw, "progress"), ovr, type);
            var m = ProgressRules.Metrics(row, p.Acts.Select(Row).ToList(), s.Today, ProgressMode.PercentComplete);
            p.Progress = m.Progress; p.Planned = m.Planned; p.Variance = m.Variance; p.ActivityCount = m.ActivityCount;
            // A status the PMO set by hand wins, exactly as on the screens.
            p.Status = stored.Length > 0 && stored != "auto" ? stored : Camel(m.Status);
            list.Add(p);
        }
        return list;
    }

    private static double R1(double x) => Math.Round(x, 1);

    private static string Link(TamkeenSnapshot s, Proj p) => s.BaseUrl.TrimEnd('/') + "/#project/" + Uri.EscapeDataString(p.Code.Length > 0 ? p.Code : p.Id);

    private static JsonObject Brief(TamkeenSnapshot s, Proj p) => new()
    {
        ["code"] = p.Code,
        ["nameAr"] = p.NameAr,
        ["name"] = p.NameEn,
        ["status"] = StatusNode(p.Status),
        ["progress"] = R1(p.Progress),
        ["planned"] = R1(p.Planned),
        ["variance"] = R1(p.Variance),
        ["sector"] = p.Sector,
        ["outcome"] = p.Outcome,
        ["initiative"] = p.Initiative,
        ["nationalLead"] = p.Lead,
        ["projectManager"] = p.Manager,
        ["start"] = p.Start?.ToString("yyyy-MM-dd"),
        ["end"] = p.End?.ToString("yyyy-MM-dd"),
        ["link"] = Link(s, p),
    };

    // ------------------------------------------------------------------ matching

    private static string Norm(string x) => x.Trim().ToLowerInvariant()
        .Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ة', 'ه').Replace('ى', 'ي').Replace("ـ", "");

    private static bool Has(string hay, string? needle) => string.IsNullOrWhiteSpace(needle) || Norm(hay).Contains(Norm(needle));

    private static bool OutcomeMatch(Proj p, string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return true;
        q = q.Trim();
        if (q.All(char.IsDigit)) return p.Outcome.StartsWith(q + ".", StringComparison.Ordinal) || p.Outcome.StartsWith(q + " ", StringComparison.Ordinal) || p.Outcome == q;
        return Has(p.Outcome, q);
    }

    private static string? Arg(JsonObject a, string k) => a[k] is JsonValue v ? v.ToString().Trim() is { Length: > 0 } x ? x : null : null;

    private static int Int(JsonObject a, string k, int def, int max)
    {
        if (a[k] is not JsonValue v) return def;
        if (v.TryGetValue<double>(out var d)) return Math.Clamp((int)d, 1, max);
        if (int.TryParse(v.ToString(), out var i)) return Math.Clamp(i, 1, max);
        return def;
    }

    private static List<Proj> Filter(List<Proj> ps, JsonObject a) => ps.Where(p =>
        Has(p.Sector, Arg(a, "sector")) && OutcomeMatch(p, Arg(a, "outcome")) && Has(p.Lead, Arg(a, "lead")) && Has(p.Manager, Arg(a, "manager"))).ToList();

    /// <summary>Finds one project by code, id or name; several name matches are reported back so Copilot can ask which one.</summary>
    private static Proj FindOne(List<Proj> ps, string q, TamkeenSnapshot s)
    {
        var exact = ps.FirstOrDefault(p => string.Equals(p.Code, q, StringComparison.OrdinalIgnoreCase) || p.Id == q);
        if (exact is not null) return exact;
        var hits = ps.Where(p => Has(p.NameAr, q) || Has(p.NameEn, q) || Has(p.Code, q)).ToList();
        if (hits.Count == 1) return hits[0];
        if (hits.Count == 0) throw new McpToolException($"No project matching \"{q}\" among the projects this person can see in Tamkeen.");
        throw new McpToolException($"Several projects match \"{q}\". Ask which one: " +
            string.Join("; ", hits.Take(10).Select(p => $"{p.Code} {(p.NameAr.Length > 0 ? p.NameAr : p.NameEn)}")));
    }

    // ------------------------------------------------------------------ dispatch

    public static JsonNode Call(string tool, JsonObject args, TamkeenSnapshot s, Viewer v)
    {
        if (v.Role == "none") throw new McpToolException("This account has no role in Tamkeen yet. Ask the PMO to add it on the Users page.");
        return tool switch
        {
            "tamkeen_portfolio_summary" => Summary(args, s, v),
            "tamkeen_search_projects" => Search(args, s, v),
            "tamkeen_get_project" => GetProject(args, s, v),
            "tamkeen_pending_approvals" => Pending(args, s, v),
            "tamkeen_overdue_activities" => Overdue(args, s, v),
            "tamkeen_kpis" => Kpis(args, s, v),
            _ => throw new McpToolException("Unknown tool."),
        };
    }

    private static JsonObject Scope(TamkeenSnapshot s, Viewer v) => new()
    {
        ["asOf"] = s.Today.ToString("yyyy-MM-dd"),
        ["viewer"] = new JsonObject
        {
            ["role"] = v.Role,
            ["sees"] = v.SeesAll ? "the whole portfolio" : v.Role == "lead" ? "the projects in their sector" : "their own projects",
        },
        ["progressBasis"] = "Average % complete of activities (Tamkeen's default view). Variance = progress − planned, in points.",
    };

    // ------------------------------------------------------------------ portfolio summary

    private static JsonObject Group(IEnumerable<Proj> g)
    {
        var list = g.ToList();
        var withActs = list.Where(p => p.ActivityCount > 0).ToList(); // same as the screens: projects without a work plan don't pull the average
        var prog = withActs.Count > 0 ? withActs.Average(p => p.Progress) : 0;
        var planned = withActs.Count > 0 ? withActs.Average(p => p.Planned) : 0;
        var counts = new JsonObject();
        foreach (var st in StatusOrder)
        {
            var n = list.Count(p => p.Status == st);
            if (n > 0) counts[st] = new JsonObject { ["count"] = n, ["ar"] = StatusLabels[st].Ar, ["en"] = StatusLabels[st].En };
        }
        return new JsonObject
        {
            ["projects"] = list.Count,
            ["progress"] = R1(prog),
            ["planned"] = R1(planned),
            ["variance"] = R1(prog - planned),
            ["statusCounts"] = counts,
            ["budget"] = Math.Round(list.Sum(p => p.Budget)),
        };
    }

    private static JsonObject Summary(JsonObject a, TamkeenSnapshot s, Viewer v)
    {
        var ps = Filter(Projects(s, v), a);
        var res = Scope(s, v);
        res["total"] = Group(ps);
        res["byOutcome"] = new JsonArray(ps.GroupBy(p => p.Outcome.Length > 0 ? p.Outcome : "—")
            .Select(g => { var o = Group(g); o["outcome"] = g.Key; return o; })
            .OrderBy(o => o["variance"]!.GetValue<double>()).Cast<JsonNode>().ToArray());
        res["bySector"] = new JsonArray(ps.GroupBy(p => p.Sector.Length > 0 ? p.Sector : "—")
            .Select(g => { var o = Group(g); o["sector"] = g.Key; return o; })
            .OrderBy(o => o["variance"]!.GetValue<double>()).Cast<JsonNode>().ToArray());
        res["furthestBehind"] = new JsonArray(ps.Where(p => p.Status is "delayed" or "atRisk").OrderBy(p => p.Variance).Take(5).Select(p => (JsonNode)Brief(s, p)).ToArray());
        res["link"] = s.BaseUrl.TrimEnd('/') + "/#exec";
        return res;
    }

    // ------------------------------------------------------------------ search

    private static JsonObject Search(JsonObject a, TamkeenSnapshot s, Viewer v)
    {
        var ps = Filter(Projects(s, v), a);
        var q = Arg(a, "query");
        if (q is not null) ps = ps.Where(p => Has(p.Code, q) || Has(p.NameAr, q) || Has(p.NameEn, q) || Has(p.Manager, q) || Has(p.Lead, q)).ToList();
        var st = Arg(a, "status");
        if (st is not null)
        {
            var want = st.Equals("behind", StringComparison.OrdinalIgnoreCase) ? new[] { "delayed", "atRisk" }
                : StatusLabels.Keys.Where(k => k.Equals(st, StringComparison.OrdinalIgnoreCase) || Has(StatusLabels[k].Ar, st) || StatusLabels[k].En.Equals(st, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (want.Length == 0) throw new McpToolException("Unknown status. Use notStarted, onTrack, atRisk, delayed, onHold, completed, closed or behind.");
            ps = ps.Where(p => want.Contains(p.Status)).ToList();
        }
        ps = (Arg(a, "sort") ?? "variance").ToLowerInvariant() switch
        {
            "progress" => ps.OrderBy(p => p.Progress).ToList(),
            "code" => ps.OrderBy(p => p.Code, StringComparer.Ordinal).ToList(),
            "end" => ps.OrderBy(p => p.End ?? DateOnly.MaxValue).ToList(),
            _ => ps.OrderBy(p => p.Variance).ToList(),
        };
        var limit = Int(a, "limit", 25, 100);
        var res = Scope(s, v);
        res["found"] = ps.Count;
        res["shown"] = Math.Min(limit, ps.Count);
        res["projects"] = new JsonArray(ps.Take(limit).Select(p => (JsonNode)Brief(s, p)).ToArray());
        return res;
    }

    // ------------------------------------------------------------------ one project

    private static int WorkingDays(DateOnly from, DateOnly to)
    {
        var n = 0;
        for (var d = from.AddDays(1); d <= to; d = d.AddDays(1))
            if (d.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday)) n++;
        return n;
    }

    private static DateOnly? DayOf(string iso) => D(iso);

    private static JsonObject GetProject(JsonObject a, TamkeenSnapshot s, Viewer v)
    {
        var q = Arg(a, "project") ?? throw new McpToolException("Say which project: its code (e.g. 1.1.2) or part of its name.");
        var all = Projects(s, v);
        var p = FindOne(all, q, s);
        var res = Scope(s, v);
        var b = Brief(s, p);
        b["description"] = S(p.Raw, "description");
        b["budget"] = Math.Round(p.Budget);
        b["actualSpend"] = p.Actual > 0 ? Math.Round(p.Actual) : null;
        b["phase"] = S(p.Raw, "phase");
        res["project"] = b;

        var rows = p.Acts.Select(x => (Raw: x, Row: Row(x))).ToList();
        res["workPackages"] = new JsonArray(rows.GroupBy(x => x.Row.WorkPackage.Length > 0 ? x.Row.WorkPackage : "—")
            .Select(g => (JsonNode)new JsonObject
            {
                ["name"] = g.Key,
                ["activities"] = g.Count(),
                ["progress"] = R1(g.Average(x => Math.Clamp(x.Row.Progress, 0, 100))),
                ["planned"] = R1(g.Select(x => ProgressRules.PlannedAt(x.Row, s.Today)).Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(0).Average()),
                ["done"] = g.Count(x => ProgressRules.State(x.Row, s.Today) == ActivityState.Done),
            }).ToArray());

        if (!v.HideOverdue)
            res["overdueActivities"] = new JsonArray(rows.Where(x => ProgressRules.State(x.Row, s.Today) == ActivityState.Overdue)
                .OrderBy(x => x.Row.PlannedEnd).Take(15)
                .Select(x => (JsonNode)new JsonObject
                {
                    ["activity"] = x.Row.Title, ["workPackage"] = x.Row.WorkPackage, ["plannedEnd"] = x.Row.PlannedEnd?.ToString("yyyy-MM-dd"),
                    ["daysLate"] = x.Row.PlannedEnd is { } e ? s.Today.DayNumber - e.DayNumber : null, ["progress"] = x.Row.Progress,
                }).ToArray());
        var in30 = s.Today.AddDays(30);
        res["dueInNext30Days"] = new JsonArray(rows.Where(x => x.Row.PlannedEnd is { } e && e >= s.Today && e <= in30 && ProgressRules.State(x.Row, s.Today) != ActivityState.Done)
            .OrderBy(x => x.Row.PlannedEnd).Take(15)
            .Select(x => (JsonNode)new JsonObject { ["activity"] = x.Row.Title, ["plannedEnd"] = x.Row.PlannedEnd?.ToString("yyyy-MM-dd"), ["progress"] = x.Row.Progress }).ToArray());

        res["openRisks"] = new JsonArray(s.Risks.Where(r => S(r, "projectId") == p.Id && S(r, "status") != "closed")
            .Select(r => (Raw: r, Score: N(r, "probability") * N(r, "impact"))).OrderByDescending(r => r.Score).Take(10)
            .Select(r => (JsonNode)new JsonObject
            {
                ["risk"] = S(r.Raw, "titleAr").Length > 0 ? S(r.Raw, "titleAr") : S(r.Raw, "title"), ["score"] = r.Score,
                ["owner"] = S(r.Raw, "owner"), ["due"] = S(r.Raw, "due"), ["mitigation"] = S(r.Raw, "mitigation"), ["status"] = S(r.Raw, "status"),
            }).ToArray());
        res["milestones"] = new JsonArray(s.Milestones.Where(m => S(m, "projectId") == p.Id).OrderBy(m => S(m, "due"), StringComparer.Ordinal).Take(15)
            .Select(m => (JsonNode)new JsonObject
            {
                ["milestone"] = S(m, "titleAr").Length > 0 ? S(m, "titleAr") : S(m, "title"), ["due"] = S(m, "due"), ["status"] = S(m, "status"),
            }).ToArray());

        var pending = PendingItems(s, [p]);
        res["waitingForApproval"] = new JsonArray(pending.Select(x => (JsonNode)x).ToArray());
        var plan = s.Plans.FirstOrDefault(pl => S(pl, "projectId") == p.Id || S(pl, "id") == p.Id);
        if (plan?["lastUpdate"] is JsonObject lu) res["lastUpdate"] = new JsonObject { ["at"] = S(lu, "at"), ["by"] = S(lu, "by") };
        if (plan?["submitted"] is JsonObject sub) res["lastSubmission"] = new JsonObject { ["at"] = S(sub, "at"), ["by"] = S(sub, "by"), ["note"] = S(sub, "note") };
        return res;
    }

    // ------------------------------------------------------------------ approvals

    private static readonly Dictionary<string, string> CrStage = new()
    {
        ["lead"] = "with the sector lead", ["pmo"] = "with the PMO", ["npc"] = "with the NPC (National Planning Council)",
    };

    private static List<JsonObject> PendingItems(TamkeenSnapshot s, List<Proj> ps)
    {
        var byId = ps.ToDictionary(p => p.Id);
        var outs = new List<(string At, JsonObject Item)>();
        JsonObject Item(string kind, Proj p, string at, string by) => new()
        {
            ["type"] = kind, ["project"] = p.Code, ["projectName"] = p.NameAr.Length > 0 ? p.NameAr : p.NameEn,
            ["since"] = at.Length >= 10 ? at[..10] : at,
            ["ageWorkingDays"] = DayOf(at) is { } d ? WorkingDays(d, s.Today) : null,
            ["submittedBy"] = by, ["link"] = Link(s, p),
        };
        foreach (var u in s.Updates.Where(u => S(u, "status") == "pending"))
            if (byId.TryGetValue(S(u, "projectId"), out var p))
            {
                var it = Item(S(u, "kind") == "submit" ? "cycle submission" : "progress update", p, S(u, "at"), S(u, "by"));
                if (u["changes"] is JsonArray ch) it["changes"] = ch.Count;
                outs.Add((S(u, "at"), it));
            }
        foreach (var c in s.Changes.Where(c => CrStage.ContainsKey(S(c, "status"))))
            if (byId.TryGetValue(S(c, "projectId"), out var p))
            {
                var at = c["history"] is JsonArray h && h.LastOrDefault() is JsonObject last ? S(last, "at") : S(c, "updatedAt");
                var it = Item("change request", p, at, S(c, "requester").Length > 0 ? S(c, "requester") : S(c, "by"));
                it["code"] = S(c, "code");
                it["step"] = CrStage[S(c, "status")];
                outs.Add((at, it));
            }
        foreach (var c in s.Closures.Where(c => S(c, "status") == "pending"))
            if (byId.TryGetValue(S(c, "projectId"), out var p))
                outs.Add((S(c, "requestedAt"), Item("closure request", p, S(c, "requestedAt"), S(c, "requestedBy"))));
        foreach (var r in s.Recovery.Where(r => S(r, "status") == "submitted"))
            if (byId.TryGetValue(S(r, "projectId"), out var p))
                outs.Add((S(r, "at"), Item("recovery plan", p, S(r, "at"), S(r, "by"))));
        return outs.OrderBy(x => x.At, StringComparer.Ordinal).Select(x => x.Item).ToList();
    }

    private static JsonObject Pending(JsonObject a, TamkeenSnapshot s, Viewer v)
    {
        var ps = Projects(s, v);
        if (Arg(a, "project") is { } q) ps = [FindOne(ps, q, s)];
        var items = PendingItems(s, ps);
        var res = Scope(s, v);
        res["note"] = "Approval deadlines: sector lead 5 working days, PMO 3; items are escalated to the head of the PMO after 10. Decisions are made in Tamkeen (Approvals page).";
        res["count"] = items.Count;
        res["items"] = new JsonArray(items.Take(100).Select(x => (JsonNode)x).ToArray());
        res["link"] = s.BaseUrl.TrimEnd('/') + "/#approvals";
        return res;
    }

    // ------------------------------------------------------------------ overdue

    private static JsonObject Overdue(JsonObject a, TamkeenSnapshot s, Viewer v)
    {
        if (v.HideOverdue) throw new McpToolException("Overdue activities aren't shown to executives in Tamkeen. Use the portfolio summary or project status instead.");
        var ps = Filter(Projects(s, v), a);
        if (Arg(a, "project") is { } q) ps = [FindOne(ps, q, s)];
        var rows = ps.SelectMany(p => p.Acts.Select(x => (P: p, Row: Row(x))))
            .Where(x => ProgressRules.State(x.Row, s.Today) == ActivityState.Overdue)
            .OrderBy(x => x.Row.PlannedEnd).ToList();
        var limit = Int(a, "limit", 30, 200);
        var res = Scope(s, v);
        res["count"] = rows.Count;
        res["byProject"] = new JsonArray(rows.GroupBy(x => x.P).OrderByDescending(g => g.Count()).Take(15)
            .Select(g => (JsonNode)new JsonObject { ["project"] = g.Key.Code, ["projectName"] = g.Key.NameAr.Length > 0 ? g.Key.NameAr : g.Key.NameEn, ["overdue"] = g.Count(), ["link"] = Link(s, g.Key) }).ToArray());
        res["activities"] = new JsonArray(rows.Take(limit).Select(x => (JsonNode)new JsonObject
        {
            ["project"] = x.P.Code, ["activity"] = x.Row.Title, ["workPackage"] = x.Row.WorkPackage,
            ["plannedEnd"] = x.Row.PlannedEnd?.ToString("yyyy-MM-dd"), ["daysLate"] = x.Row.PlannedEnd is { } e ? s.Today.DayNumber - e.DayNumber : null,
            ["progress"] = x.Row.Progress, ["projectManager"] = x.P.Manager,
        }).ToArray());
        return res;
    }

    // ------------------------------------------------------------------ KPIs

    private static JsonObject Kpis(JsonObject a, TamkeenSnapshot s, Viewer v)
    {
        if (!v.SeesKpis) throw new McpToolException("KPIs are available to the PMO and executives in Tamkeen.");
        var cat = (Arg(a, "category") ?? "strategic").ToLowerInvariant() == "ministry" ? "ministry" : "strategic";
        var defs = s.KpiDefinitions?[cat] as JsonArray ?? [];
        var ps = Projects(s, v);
        var byCode = ps.Where(p => p.Code.Length > 0).GroupBy(p => p.Code).ToDictionary(g => g.Key, g => g.First());
        var docs = s.Kpis.ToDictionary(k => S(k, "id"), k => k);
        var outcome = Arg(a, "outcome");
        var q = Arg(a, "query");
        var list = new JsonArray();
        foreach (var k in defs.OfType<JsonObject>())
        {
            var id = S(k, "id");
            if (outcome is not null && S(k, "outcome") != outcome.Trim()) continue;
            if (q is not null && !Has(id, q) && !Has(S(k, "code"), q) && !Has(S(k, "name"), q)) continue;
            var links = new List<(Proj P, int W)>();
            if (k["links"] is JsonArray la)
                foreach (var l in la.OfType<JsonArray>())
                    if (l.Count >= 2 && byCode.TryGetValue(l[0]?.ToString() ?? "", out var lp))
                        links.Add((lp, l[1] is JsonValue wv && wv.TryGetValue<int>(out var w) ? w : 1));
            // Same rule as the KPIs page: a completed or closed project counts as 100%.
            var inputs = links.Select(x => new KpiProjectInput(x.P.Progress, x.P.Planned,
                x.P.Status switch { "completed" => ProjectStatus.Completed, "closed" => ProjectStatus.Closed, _ => ProjectStatus.OnTrack }, x.W)).ToList();
            var d = KpiRules.Delivery(inputs);
            docs.TryGetValue(id, out var doc);
            var node = new JsonObject
            {
                ["code"] = id,
                ["ministryCode"] = S(k, "code").Length > 0 ? S(k, "code") : null,
                ["name"] = S(k, "name"),
                ["outcome"] = S(k, "outcome"),
                ["linkedProjects"] = d.LinkedProjects,
                ["deliveryProgress"] = d.LinkedProjects > 0 ? R1(d.Progress) : null,
                ["deliveryPlanned"] = d.LinkedProjects > 0 ? R1(d.Planned) : null,
                ["deliveryVariance"] = d.LinkedProjects > 0 ? R1(d.Variance) : null,
                ["deliveryStatus"] = d.Status is { } st ? StatusNode(Camel(st)) : new JsonObject { ["code"] = "noLinks", ["ar"] = "لا مشاريع مرتبطة", ["en"] = "No linked projects" },
                ["projects"] = new JsonArray(links.Select(x => (JsonNode)new JsonObject { ["code"] = x.P.Code, ["status"] = x.P.Status, ["progress"] = R1(x.P.Progress) }).ToArray()),
                ["unit"] = S(doc, "unit").Length > 0 ? S(doc, "unit") : S(k, "unit"),
                ["baseline"] = Nn(doc, "baseline"),
                ["baselineYear"] = S(doc, "baseYear"),
                ["target"] = Nn(doc, "target") ?? Nn(k, "target"),
                ["targetYear"] = S(doc, "targetYear"),
                ["current"] = Nn(doc, "current"),
                ["currentYear"] = S(doc, "curYear"),
                ["dataAvailability"] = S(k, "data") switch { "ok" => "available", "partial" => "partial", "none" => "not available yet", _ => null },
                ["proposed"] = k["proposed"] is JsonValue pv && pv.TryGetValue<bool>(out var pb) && pb ? true : null,
                ["higherIsBetter"] = S(doc, "better") switch { "up" => true, "down" => false, _ => (bool?)null },
                ["signedOff"] = doc?["signoff"] is JsonObject so && S(so, "status") == "approved",
            };
            if (doc?["history"] is JsonObject h && h.Count > 0)
            {
                var last = h.Where(x => x.Value is JsonValue).OrderBy(x => x.Key, StringComparer.Ordinal).Last();
                node["latestYear"] = last.Key;
                node["latestValue"] = Nn(h, last.Key);
            }
            list.Add(node);
        }
        var res = Scope(s, v);
        res["category"] = cat == "strategic" ? "Strategic KPIs (NDS3)" : "Ministry KPIs";
        res["deliveryNote"] = "Delivery progress = impact-weighted progress of the linked projects (high 3, medium 2, low 1). It shows whether the projects feeding the KPI are on plan, not the KPI value itself.";
        res["count"] = list.Count;
        res["kpis"] = list;
        res["link"] = s.BaseUrl.TrimEnd('/') + "/#kpis";
        return res;
    }
}
