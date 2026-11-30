using System.IO.Compression;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MKAsh.Api.Data;
using MKAsh.Api.Services;

namespace MKAsh.Api.Controllers;

/// <summary>
/// Moves data from the Tamkeen dashboard (or a backup) into the system, and exports a full backup.
///
/// Two file formats:
/// - JSON: { "collections": { "projects": [ { "id": "...", ... } ], "access": [ ... ], ... } } — records only.
/// - ZIP (a full backup): tamkeen-backup.json (the JSON above) plus every uploaded file (evidence,
///   charters, closure reports) under files/, listed in files/manifest.json. Use this to move Tamkeen
///   from one server to another without losing attachments.
///
/// Records are matched by id and files by their id, so importing the same file twice changes nothing.
/// </summary>
[ApiController, Route("api")]
public class ImportController(PmsDbContext db, Account me) : ControllerBase
{
    /// <summary>Largest import accepted (a full backup with all attachments).</summary>
    public const long MaxImportBytes = 2L * 1024 * 1024 * 1024;

    public record FileEntry(string Id, string FileName, string ContentType, long Size, string? UploadedBy, DateTime UploadedAt);

    [HttpPost("import"), RequestSizeLimit(MaxImportBytes), RequestFormLimits(MultipartBodyLengthLimit = MaxImportBytes)]
    public async Task<IActionResult> Import(CancellationToken ct)
    {
        if (!await me.IsAdminAsync(ct)) return StatusCode(403, new { error = "Only the PMO can import data." });

        // Copy the upload to a temporary file: a zip needs a seekable stream, and large backups shouldn't sit in memory.
        var tmp = Path.Combine(Path.GetTempPath(), "tamkeen-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var f = System.IO.File.Create(tmp)) await Request.Body.CopyToAsync(f, ct);
            var isZip = false;
            await using (var f = System.IO.File.OpenRead(tmp))
            {
                var sig = new byte[4];
                isZip = await f.ReadAsync(sig, ct) == 4 && sig[0] == 0x50 && sig[1] == 0x4B && sig[2] == 0x03 && sig[3] == 0x04;
            }
            if (!isZip)
            {
                await using var f = System.IO.File.OpenRead(tmp);
                using var json = await JsonDocument.ParseAsync(f, cancellationToken: ct);
                return await ImportRecords(json.RootElement, null, ct);
            }

            using var zip = ZipFile.OpenRead(tmp);
            var main = zip.GetEntry("tamkeen-backup.json");
            if (main is null) return BadRequest(new { error = "This zip isn't a Tamkeen backup (tamkeen-backup.json is missing)." });
            var files = new Dictionary<string, object>();
            var manifestEntry = zip.GetEntry("files/manifest.json");
            if (manifestEntry is not null)
            {
                List<FileEntry> manifest;
                await using (var ms = manifestEntry.Open())
                    manifest = await JsonSerializer.DeserializeAsync<List<FileEntry>>(ms, new JsonSerializerOptions(JsonSerializerDefaults.Web), ct) ?? new();
                var existing = (await db.Assets.Select(a => a.Id).ToListAsync(ct)).ToHashSet();
                int added = 0, same = 0, missing = 0;
                foreach (var m in manifest)
                {
                    if (string.IsNullOrWhiteSpace(m.Id) || m.Id.Length > 40 || m.Id.Contains('/') || m.Id.Contains('\\')) continue;
                    if (existing.Contains(m.Id)) { same++; continue; }
                    var entry = zip.GetEntry("files/" + m.Id);
                    if (entry is null) { missing++; continue; }
                    using var ms = new MemoryStream();
                    await using (var es = entry.Open()) await es.CopyToAsync(ms, ct);
                    db.Assets.Add(new Asset
                    {
                        Id = m.Id, FileName = m.FileName, ContentType = m.ContentType, Size = ms.Length,
                        Data = ms.ToArray(), UploadedBy = m.UploadedBy, UploadedAt = m.UploadedAt,
                    });
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear(); // keep memory flat while loading many files
                    existing.Add(m.Id);
                    added++;
                }
                files["files"] = new { added, unchanged = same, missing };
            }
            await using (var ms = main.Open())
            {
                using var json = await JsonDocument.ParseAsync(ms, cancellationToken: ct);
                return await ImportRecords(json.RootElement, files, ct);
            }
        }
        catch (JsonException)
        {
            return BadRequest(new { error = "The file isn't valid JSON or a Tamkeen backup." });
        }
        catch (InvalidDataException)
        {
            return BadRequest(new { error = "The zip file is damaged." });
        }
        finally
        {
            try { System.IO.File.Delete(tmp); } catch (IOException) { /* best effort */ }
        }
    }

    private async Task<IActionResult> ImportRecords(JsonElement body, Dictionary<string, object>? extra, CancellationToken ct)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("collections", out var colls) || colls.ValueKind != JsonValueKind.Object)
            return BadRequest(new { error = "Expected { \"collections\": { ... } }." });

        var now = DateTime.UtcNow;
        var counts = new Dictionary<string, object>();
        foreach (var c in colls.EnumerateObject())
        {
            if (!DocsRules.Collections.Contains(c.Name) || c.Value.ValueKind != JsonValueKind.Array) { counts[c.Name] = "skipped"; continue; }
            var existing = await db.Docs.Where(d => d.Collection == c.Name).ToDictionaryAsync(d => d.Id, ct);
            int added = 0, updated = 0, same = 0;
            foreach (var item in c.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var idEl) || idEl.GetString() is not { Length: > 0 } id) continue;
                var data = new Dictionary<string, JsonElement>();
                foreach (var p in item.EnumerateObject()) if (p.Name != "id") data[p.Name] = p.Value;
                var json = JsonSerializer.Serialize(data);
                string? oldJson = null;
                if (existing.TryGetValue(id, out var doc))
                {
                    if (!doc.Deleted && JsonEquivalent(doc.Json, json)) { same++; continue; }
                    if (!doc.Deleted) oldJson = doc.Json;
                    updated++;
                }
                else
                {
                    db.Docs.Add(doc = new Doc { Collection = c.Name, Id = id });
                    existing[id] = doc;
                    added++;
                }
                doc.Json = json;
                doc.Deleted = false;
                doc.Version = Math.Max(now.Ticks, doc.Version + 1);
                doc.UpdatedAt = now;
                doc.UpdatedBy = me.Email;
                db.History.Add(ChangeHistory.Entry(c.Name, id, "import", oldJson, json, me.Email, now));
            }
            counts[c.Name] = new { added, updated, unchanged = same };
        }
        await db.SaveChangesAsync(ct);
        if (extra is not null) foreach (var kv in extra) counts[kv.Key] = kv.Value;
        return Ok(new { imported = counts });
    }

    /// <summary>
    /// Full backup of every collection. Default: records only (JSON).
    /// With ?files=true: a zip with the records and every uploaded file, for moving to another server.
    /// </summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] bool files, CancellationToken ct)
    {
        if (!await me.IsAdminAsync(ct)) return StatusCode(403, new { error = "Only the PMO can export data." });
        var rows = await db.Docs.AsNoTracking().Where(d => !d.Deleted && d.Collection != "_system").OrderBy(d => d.Collection).ThenBy(d => d.Id).ToListAsync(ct);
        var collections = DocsRules.Collections.OrderBy(x => x).ToDictionary(c => c, c => rows.Where(r => r.Collection == c).Select(r =>
        {
            var o = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(r.Json) ?? new();
            var withId = new Dictionary<string, object> { ["id"] = r.Id };
            foreach (var kv in o) withId[kv.Key] = kv.Value;
            return withId;
        }).ToList());
        var backup = JsonSerializer.SerializeToUtf8Bytes(new { source = "Tamkeen", exportedAt = DateTime.UtcNow, collections });
        var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd");
        if (!files) return File(backup, "application/json", $"tamkeen-backup-{stamp}.json");

        // Build the zip in a temporary file (deleted when the download finishes), one attachment at a time.
        var tmp = Path.Combine(Path.GetTempPath(), "tamkeen-export-" + Guid.NewGuid().ToString("N") + ".zip");
        var list = await db.Assets.AsNoTracking()
            .Select(a => new FileEntry(a.Id, a.FileName, a.ContentType, a.Size, a.UploadedBy, a.UploadedAt))
            .ToListAsync(ct);
        await using (var fs = System.IO.File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("tamkeen-backup.json", CompressionLevel.Optimal);
            await using (var s = e.Open()) await s.WriteAsync(backup, ct);
            foreach (var a in list)
            {
                var data = await db.Assets.AsNoTracking().Where(x => x.Id == a.Id).Select(x => x.Data).FirstAsync(ct);
                var fe = zip.CreateEntry("files/" + a.Id, CompressionLevel.Fastest);
                await using var s = fe.Open();
                await s.WriteAsync(data, ct);
            }
            var m = zip.CreateEntry("files/manifest.json", CompressionLevel.Optimal);
            await using (var s = m.Open())
                await JsonSerializer.SerializeAsync(s, list, new JsonSerializerOptions(JsonSerializerDefaults.Web), ct);
        }
        var stream = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        return File(stream, "application/zip", $"tamkeen-full-backup-{stamp}.zip");
    }

    private static bool JsonEquivalent(string a, string b)
    {
        try { return System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(a), System.Text.Json.Nodes.JsonNode.Parse(b)); }
        catch { return false; }
    }
}
