using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MKAsh.Api.Data;
using MKAsh.Api.Services;

namespace MKAsh.Api.Controllers;

/// <summary>The dashboard's collections, stored in the database.</summary>
[ApiController, Route("api/docs")]
public class DocsController(PmsDbContext db, Account me, ProjectAccess access) : ControllerBase
{
    private static JsonNode? Parse(string json) => JsonNode.Parse(json);

    /// <summary>All current records of one collection.</summary>
    [HttpGet("{collection}")]
    public async Task<IActionResult> List(string collection, CancellationToken ct)
    {
        if (!DocsRules.Collections.Contains(collection)) return NotFound(new { error = "Unknown collection." });
        var now = DateTime.UtcNow.Ticks;
        var rows = await db.Docs.AsNoTracking().Where(d => d.Collection == collection && !d.Deleted).ToListAsync(ct);
        return Ok(new { now, docs = rows.Select(d => new { id = d.Id, v = d.Version.ToString(), data = Parse(d.Json) }) });
    }

    /// <summary>
    /// Everything changed since a point in time (UTC ticks), across collections. Drives live updates.
    /// (Not under /api/docs: "changes" is also the name of the change-requests collection.)
    /// </summary>
    [HttpGet("/api/sync")]
    public async Task<IActionResult> Changes([FromQuery] long since, CancellationToken ct)
    {
        var now = DateTime.UtcNow.Ticks;
        // Look back 5 seconds so writes committed while the last poll ran are not missed (re-applying is harmless).
        var from = Math.Max(0, since - TimeSpan.FromSeconds(5).Ticks);
        var rows = await db.Docs.AsNoTracking().Where(d => d.Version > from && d.Collection != "_system").OrderBy(d => d.Version).Take(5000).ToListAsync(ct);
        return Ok(new
        {
            now,
            changes = rows.Where(d => DocsRules.Collections.Contains(d.Collection))
                .Select(d => new { collection = d.Collection, id = d.Id, v = d.Version.ToString(), deleted = d.Deleted, data = d.Deleted ? null : Parse(d.Json) }),
        });
    }

    /// <summary>
    /// Edit-conflict protection. The page sends the version of the record it last saw (If-Match).
    /// If someone else has saved the record since, nothing is written and the page gets the current
    /// version back (409), so a stale screen can never silently overwrite a newer change.
    /// Requests without If-Match (imports, scripts) are not checked.
    /// </summary>
    private IActionResult? CheckConflict(Doc? doc)
    {
        var header = Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(header)) return null;
        if (!long.TryParse(header.Replace("W/", "").Trim().Trim('"'), out var expected)) return null;
        var current = doc is { Deleted: false } ? doc.Version : 0;
        if (expected == current) return null;
        return StatusCode(409, new
        {
            error = "conflict",
            message = "Someone else saved this a moment ago. Your screen now shows their version; please make your change again.",
            version = current.ToString(),
            deleted = current == 0,
            current = current == 0 ? null : Parse(doc!.Json),
        });
    }

    [HttpPut("{collection}/{id}")]
    public async Task<IActionResult> Put(string collection, string id, [FromBody] JsonElement body, CancellationToken ct)
    {
        if (!DocsRules.Collections.Contains(collection)) return NotFound(new { error = "Unknown collection." });
        if (string.IsNullOrWhiteSpace(id) || id.Length > 200) return BadRequest(new { error = "Bad id." });
        if (body.ValueKind != JsonValueKind.Object) return BadRequest(new { error = "A record must be a JSON object." });
        var json = body.GetRawText();
        if (Encoding.UTF8.GetByteCount(json) > DocsRules.MaxJsonBytes) return StatusCode(413, new { error = "Record too large." });
        var neu = JsonNode.Parse(json) as JsonObject ?? new JsonObject();
        var doc = await db.Docs.FirstOrDefaultAsync(d => d.Collection == collection && d.Id == id, ct);
        if (CheckConflict(doc) is { } conflict) return conflict;
        var old = doc is { Deleted: false } ? JsonNode.Parse(doc.Json) as JsonObject : null;
        var admin = await me.IsAdminAsync(ct);
        // The system owner has full authority (Dec 2026): no PMO-only, scope, self-approval or freeze rule applies.
        // Every change is still recorded in the history under their email.
        var owner = await me.IsOwnerAsync(ct);
        if (!owner && DocsRules.AdminOnly.Contains(collection) && !admin &&
            !(collection == "kpis" && (GovernanceRules.IsKpiOwnerValueUpdate(old, neu, me.Email) || await me.IsKpiEditorAsync(ct))) &&
            !(collection == "decisions" && (GovernanceRules.IsDecisionOwnerUpdate(old, neu, me.Email) || await GovernanceRules.IsLeadSectorDecisionAsync(old, neu, access, ct))))
            return StatusCode(403, new { error = "Only the PMO can change this." });
        var refusal = owner ? null : await GovernanceRules.CheckPutAsync(collection, id, neu, old, me.Email, admin, access, db, ct);
        if (refusal is not null) return StatusCode(refusal.Status, new { error = refusal.Error });

        var now = DateTime.UtcNow;
        var oldJson = doc is { Deleted: false } ? doc.Json : null;
        if (doc is null) db.Docs.Add(doc = new Doc { Collection = collection, Id = id });
        doc.Json = json;
        doc.Deleted = false;
        doc.Version = Math.Max(now.Ticks, doc.Version + 1);
        doc.UpdatedAt = now;
        doc.UpdatedBy = me.Email;
        db.History.Add(ChangeHistory.Entry(collection, id, oldJson is null ? "create" : "update", oldJson, json, me.Email, now));
        await db.SaveChangesAsync(ct);
        Response.Headers["X-Version"] = doc.Version.ToString();
        return NoContent();
    }

    [HttpDelete("{collection}/{id}")]
    public async Task<IActionResult> Delete(string collection, string id, CancellationToken ct)
    {
        if (!DocsRules.Collections.Contains(collection)) return NotFound(new { error = "Unknown collection." });
        if (DocsRules.AdminOnly.Contains(collection) && !await me.IsAdminAsync(ct)) return StatusCode(403, new { error = "Only the PMO can change this." });
        var doc = await db.Docs.FirstOrDefaultAsync(d => d.Collection == collection && d.Id == id, ct);
        if (doc is null) return NoContent();
        if (CheckConflict(doc) is { } conflict) return conflict;
        var refusal = await GovernanceRules.CheckDeleteAsync(collection, id, doc.Deleted ? null : JsonNode.Parse(doc.Json) as JsonObject, await me.IsOwnerAsync(ct), access, ct);
        if (refusal is not null) return StatusCode(refusal.Status, new { error = refusal.Error });
        // Kept as a tombstone so other open screens learn about the deletion.
        var now = DateTime.UtcNow;
        if (!doc.Deleted) db.History.Add(ChangeHistory.Entry(collection, id, "delete", doc.Json, null, me.Email, now));
        doc.Deleted = true;
        doc.Json = "{}";
        doc.Version = Math.Max(now.Ticks, doc.Version + 1);
        doc.UpdatedAt = now;
        doc.UpdatedBy = me.Email;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}
