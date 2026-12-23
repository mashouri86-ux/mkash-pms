using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace MKAsh.Api.Data;

/// <summary>
/// First load of an empty database from database/seed/docs:
///   seed.json   — the 50 PQI projects (plus archived/merged ones) and their work plans
///   access.json — optional list of people and roles (kept out of Git: it holds ministry emails)
/// Any other {collection}.json file (a JSON array of objects with an "id") is loaded into that collection.
/// </summary>
public class Seeder(PmsDbContext db, ILogger<Seeder> log)
{
    public async Task SeedAsync(string dir, CancellationToken ct = default)
    {
        if (await db.Docs.AnyAsync(ct)) { log.LogInformation("Database already has data; seeding skipped."); return; }
        if (!Directory.Exists(dir)) { log.LogWarning("Seed folder {Dir} not found.", dir); return; }

        var now = DateTime.UtcNow;
        var n = 0;
        void Add(string coll, JsonObject o)
        {
            var id = o["id"]?.ToString();
            if (string.IsNullOrEmpty(id)) return;
            o.Remove("id");
            db.Docs.Add(new Doc { Collection = coll, Id = id, Json = o.ToJsonString(), Version = now.Ticks, UpdatedAt = now, UpdatedBy = "seed" });
            n++;
        }

        foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.EndsWith(".example", StringComparison.OrdinalIgnoreCase)) continue;
            var root = JsonNode.Parse(await File.ReadAllTextAsync(file, ct));
            if (name == "seed" && root is JsonObject seed)
            {
                foreach (var p in seed["projects"]?.AsArray() ?? new JsonArray()) if (p is JsonObject o) Add("projects", (JsonObject)o.DeepClone());
                foreach (var p in seed["plans"]?.AsArray() ?? new JsonArray()) if (p is JsonObject o) Add("plans", (JsonObject)o.DeepClone());
            }
            else if (root is JsonArray arr && DocsRules.Collections.Contains(name))
            {
                foreach (var x in arr) if (x is JsonObject o) Add(name, (JsonObject)o.DeepClone());
            }
        }
        await db.SaveChangesAsync(ct);
        log.LogInformation("Seeded {Count} records from {Dir}.", n, dir);
    }

    /// <summary>
    /// Brings the KPI values in database/seed/docs/kpis.json into a database that already has data
    /// (the first load only fills an empty database). Each record carries a "src" tag; a record already
    /// carrying the same tag is left alone, so this runs once per KPI update.
    ///   - KPI never touched by a person (last written by "seed" or "setup"): replaced by the new values.
    ///   - KPI a person has edited: their values stay; only fields that are still empty are filled in.
    ///   - KPI missing: added. A KPI someone deleted stays deleted.
    /// </summary>
    public async Task UpdateKpisAsync(string dir, CancellationToken ct = default)
    {
        var file = Path.Combine(dir, "kpis.json");
        if (!File.Exists(file)) return;
        if (JsonNode.Parse(await File.ReadAllTextAsync(file, ct)) is not JsonArray arr) return;
        var now = DateTime.UtcNow;
        var existing = await db.Docs.Where(d => d.Collection == "kpis").ToDictionaryAsync(d => d.Id, ct);
        int added = 0, replaced = 0, filled = 0;
        foreach (var r in arr.OfType<JsonObject>())
        {
            var id = r["id"]?.ToString();
            var src = r["src"]?.ToString();
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(src)) continue;
            var o = (JsonObject)r.DeepClone();
            o.Remove("id");
            if (!existing.TryGetValue(id, out var doc))
            {
                db.Docs.Add(doc = new Doc { Collection = "kpis", Id = id, Json = o.ToJsonString(), Version = now.Ticks, UpdatedAt = now, UpdatedBy = "seed" });
                db.History.Add(MKAsh.Api.Services.ChangeHistory.Entry("kpis", id, "create", null, doc.Json, "seed", now));
                existing[id] = doc;
                added++;
                continue;
            }
            if (doc.Deleted) continue;
            var cur = JsonNode.Parse(doc.Json) as JsonObject ?? new JsonObject();
            if (cur["src"]?.ToString() == src) continue;
            var oldJson = doc.Json;
            if (doc.UpdatedBy is "seed" or "setup") { cur = o; replaced++; }
            else
            {
                foreach (var (k, v) in o)
                {
                    var c = cur[k];
                    var empty = c is null || (c is JsonValue cv && cv.TryGetValue<string>(out var str) && str.Length == 0) || (c is JsonObject co && co.Count == 0);
                    if (empty && v is not null) cur[k] = v.DeepClone();
                }
                cur["src"] = src;
                filled++;
            }
            doc.Json = cur.ToJsonString();
            doc.Version = Math.Max(now.Ticks, doc.Version + 1);
            doc.UpdatedAt = now;
            if (doc.UpdatedBy is "seed" or "setup") doc.UpdatedBy = "seed";
            db.History.Add(MKAsh.Api.Services.ChangeHistory.Entry("kpis", id, "update", oldJson, doc.Json, "seed", now));
        }
        if (added + replaced + filled == 0) return;
        await db.SaveChangesAsync(ct);
        log.LogInformation("KPI update: {Added} added, {Replaced} replaced, {Filled} kept (edited by a person; empty fields filled).", added, replaced, filled);
    }

    /// <summary>
    /// Pms:KpiEditors: make sure each listed person is on the Users list (as an executive, if they are new)
    /// and marked as able to edit every KPI. Runs on every start; the setting is the source of truth.
    /// </summary>
    public static async Task EnsureKpiEditorsAsync(PmsDbContext db, IReadOnlyList<(string Email, string Name)> editors, ILogger log, CancellationToken ct = default)
    {
        if (editors.Count == 0) return;
        var now = DateTime.UtcNow;
        var access = await db.Docs.Where(d => d.Collection == "access" && !d.Deleted).ToListAsync(ct);
        var changed = 0;
        foreach (var (email, name) in editors)
        {
            var doc = access.FirstOrDefault(d => string.Equals(JsonNode.Parse(d.Json)?["email"]?.ToString()?.Trim(), email, StringComparison.OrdinalIgnoreCase));
            JsonObject o;
            string? oldJson = null;
            if (doc is null)
            {
                var id = "a-kpi-" + new string(email.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());
                doc = await db.Docs.FirstOrDefaultAsync(d => d.Collection == "access" && d.Id == id, ct);
                if (doc is null) db.Docs.Add(doc = new Doc { Collection = "access", Id = id });
                else oldJson = doc.Deleted ? null : doc.Json;
                o = new JsonObject { ["id"] = id, ["email"] = email, ["name"] = name.Length > 0 ? name : email, ["role"] = "executive", ["kpiEditor"] = true, ["by"] = "setup", ["updatedAt"] = now.ToString("o") };
            }
            else
            {
                o = JsonNode.Parse(doc.Json) as JsonObject ?? new JsonObject();
                if (o["kpiEditor"] is JsonValue v && v.TryGetValue<bool>(out var b) && b) continue;
                oldJson = doc.Json;
                o["kpiEditor"] = true;
                o["updatedAt"] = now.ToString("o");
            }
            doc.Json = o.ToJsonString();
            doc.Deleted = false;
            doc.Version = Math.Max(now.Ticks, doc.Version + 1);
            doc.UpdatedAt = now;
            doc.UpdatedBy = "setup";
            db.History.Add(MKAsh.Api.Services.ChangeHistory.Entry("access", doc.Id, oldJson is null ? "create" : "update", oldJson, doc.Json, "setup", now));
            changed++;
        }
        if (changed == 0) return;
        await db.SaveChangesAsync(ct);
        log.LogInformation("Pms:KpiEditors: {Count} person(s) added or marked as KPI editors.", changed);
    }
}
