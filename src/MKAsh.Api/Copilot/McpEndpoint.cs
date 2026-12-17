using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using MKAsh.Api.Data;
using MKAsh.Api.Services;
using MKAsh.Core.Copilot;

namespace MKAsh.Api.Copilot;

/// <summary>
/// Tamkeen for Microsoft 365 Copilot: a read-only Model Context Protocol (MCP) server at /mcp.
/// Copilot calls it on behalf of the signed-in person (Microsoft Entra single sign-on), and every answer is limited to
/// what that person sees in Tamkeen. Nothing can be changed through it. Off unless Copilot:Enabled is true.
/// See docs/copilot.md.
/// </summary>
public static class McpEndpoint
{
    public const string Path = "/mcp";

    /// <summary>
    /// Sign-in for /mcp: a Microsoft Entra access token (Copilot, in production) or Tamkeen's own sign-in cookie
    /// (the Copilot preview page, /system/copilot.html). Test systems only have the cookie.
    /// </summary>
    public static AuthorizationPolicy Policy(bool devAuth) => devAuth
        ? new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()
        : new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme, CookieAuthenticationDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build();

    public static void Map(WebApplication app, bool devAuth)
    {
        if (!app.Configuration.GetValue("Copilot:Enabled", false)) return;
        var policy = Policy(devAuth);
        app.MapPost(Path, Handle).RequireAuthorization(policy).DisableAntiforgery();
        // Stateless server: no event stream to open and no session to end.
        app.MapMethods(Path, ["GET", "DELETE"], () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed)).RequireAuthorization(policy);
    }

    private static async Task<IResult> Handle(HttpContext ctx, PmsDbContext db, Account me, ProjectAccess access,
        IWebHostEnvironment web, IConfiguration cfg, ILoggerFactory logs, CancellationToken ct)
    {
        var log = logs.CreateLogger("Tamkeen.Copilot");
        // JSON only: a browser on another site can't send that without permission (CORS), so the sign-in cookie can't be misused.
        if (!ctx.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        JsonNode? message;
        try { message = await JsonNode.ParseAsync(ctx.Request.Body, cancellationToken: ct); }
        catch (System.Text.Json.JsonException) { return Results.Json(McpServer.Error(null, -32700, "Parse error: the body isn't JSON."), statusCode: 400); }

        // Load the data only when a tool is actually called (initialize and tools/list need none).
        TamkeenSnapshot? snap = null;
        Viewer? viewer = null;
        var all = new List<JsonObject>();
        if (message is JsonArray batch) all.AddRange(batch.OfType<JsonObject>());
        else if (message is JsonObject single) all.Add(single);
        var calls = all.Where(m => m["method"]?.ToString() == "tools/call").ToList();
        if (calls.Count > 0)
        {
            viewer = await ViewerAsync(db, me, access, ct);
            snap = await SnapshotAsync(db, web, cfg, ctx, ct);
            foreach (var c in calls)
                log.LogInformation("Copilot: {Email} ({Role}) called {Tool} {Args}", viewer.Email, viewer.Role, c["params"]?["name"]?.ToString(), c["params"]?["arguments"]?.ToJsonString());
        }

        JsonNode? reply;
        try
        {
            reply = McpServer.Handle(message, TamkeenTools.Definitions, (name, args) => TamkeenTools.Call(name, args, snap!, viewer!), TamkeenTools.Instructions);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Copilot tool failed for {Email}", me.Email);
            var id = message is JsonObject req ? req["id"]?.DeepClone() : null;
            reply = McpServer.Error(id, -32603, "Tamkeen couldn't answer this time. The error has been logged.");
        }
        if (reply is null) return Results.StatusCode(StatusCodes.Status202Accepted);
        return Results.Text(reply.ToJsonString(McpServer.Json), "application/json; charset=utf-8");
    }

    /// <summary>The asking person's role and the projects they may see, by the same rules as the screens.</summary>
    private static async Task<Viewer> ViewerAsync(PmsDbContext db, Account me, ProjectAccess access, CancellationToken ct)
    {
        var email = me.Email;
        if (await me.IsAdminAsync(ct)) return new Viewer(email, "pmo", true, new HashSet<string>());
        var recs = await db.Docs.AsNoTracking()
            .Where(d => !d.Deleted && (d.Collection == "access" || d.Collection == "roles") && d.Json.Contains(email))
            .Select(d => d.Json).ToListAsync(ct);
        var roles = recs.Select(j => JsonNode.Parse(j) as JsonObject).Where(n => n is not null &&
                (string.Equals(n["email"]?.ToString()?.Trim(), email, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n["uid"]?.ToString()?.Trim(), email, StringComparison.OrdinalIgnoreCase)))
            .Select(n => n!["role"]?.ToString() ?? "").ToList();
        if (roles.Contains("executive")) return new Viewer(email, "executive", true, new HashSet<string>());
        var scope = await access.GetAsync(ct);
        var role = scope.IsLead || roles.Contains("lead") ? "lead" : scope.Projects.Count > 0 ? "pm" : "none";
        return new Viewer(email, role, false, scope.Projects);
    }

    private static readonly string[] Collections = ["projects", "plans", "risks", "milestones", "updates", "changes", "closures", "recovery", "kpis"];

    private static async Task<TamkeenSnapshot> SnapshotAsync(PmsDbContext db, IWebHostEnvironment web, IConfiguration cfg, HttpContext ctx, CancellationToken ct)
    {
        var rows = await db.Docs.AsNoTracking().Where(d => !d.Deleted && Collections.Contains(d.Collection))
            .Select(d => new { d.Collection, d.Id, d.Json }).ToListAsync(ct);
        List<JsonObject> Of(string c) => rows.Where(r => r.Collection == c).Select(r =>
        {
            var n = JsonNode.Parse(r.Json) as JsonObject ?? new JsonObject();
            if (n["id"] is null) n["id"] = r.Id;
            return n;
        }).ToList();
        JsonObject? defs = null;
        var file = System.IO.Path.Combine(web.WebRootPath ?? "", "data", "kpis.json");
        if (File.Exists(file)) defs = JsonNode.Parse(await File.ReadAllTextAsync(file, ct)) as JsonObject;
        var baseUrl = cfg["Copilot:PublicUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl)) baseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
        return new TamkeenSnapshot
        {
            Projects = Of("projects"), Plans = Of("plans"), Risks = Of("risks"), Milestones = Of("milestones"),
            Updates = Of("updates"), Changes = Of("changes"), Closures = Of("closures"), Recovery = Of("recovery"), Kpis = Of("kpis"),
            KpiDefinitions = defs,
            Today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3)), // Qatar
            BaseUrl = baseUrl,
        };
    }
}
