using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MKAsh.Api.Data;
using MKAsh.Api.Services;

namespace MKAsh.Api.Controllers;

/// <summary>
/// The change history (audit trail), for the PMO: every save, deletion and import, newest first,
/// with who made it, when, and what changed field by field.
/// </summary>
[ApiController, Route("api/history")]
public class HistoryController(PmsDbContext db, Account me) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? collection, [FromQuery] string? docId, [FromQuery] string? projectId,
        [FromQuery] string? by, [FromQuery] long? before, [FromQuery] int take = 50, CancellationToken ct = default)
    {
        if (!await me.IsAdminAsync(ct)) return StatusCode(403, new { error = "Only the PMO can see the change history." });
        take = Math.Clamp(take, 1, 200);
        var q = db.History.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(collection)) q = q.Where(h => h.Collection == collection);
        if (!string.IsNullOrWhiteSpace(docId)) q = q.Where(h => h.DocId == docId);
        if (!string.IsNullOrWhiteSpace(projectId)) q = q.Where(h => h.ProjectId == projectId);
        if (!string.IsNullOrWhiteSpace(by)) { var b = by.Trim().ToLower(); q = q.Where(h => h.ChangedBy != null && h.ChangedBy.ToLower().Contains(b)); }
        if (before is > 0) q = q.Where(h => h.Id < before);
        var rows = await q.OrderByDescending(h => h.Id).Take(take + 1).ToListAsync(ct);
        var more = rows.Count > take;
        return Ok(new
        {
            more,
            items = rows.Take(take).Select(h => new
            {
                id = h.Id,
                collection = h.Collection,
                docId = h.DocId,
                projectId = h.ProjectId,
                action = h.Action,
                changedBy = h.ChangedBy,
                changedAt = DateTime.SpecifyKind(h.ChangedAt, DateTimeKind.Utc),
                changes = ChangeHistory.Diff(h.OldJson, h.NewJson),
            }),
        });
    }
}
