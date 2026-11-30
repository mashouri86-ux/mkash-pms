using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using MKAsh.Api.Data;

namespace MKAsh.Api.Services;

/// <summary>
/// The change history (audit trail): who changed which record, when, and the values before and after.
/// </summary>
public static class ChangeHistory
{
    /// <summary>One field that changed: its path in the record, and the value before and after (shortened).</summary>
    public record Change(string Path, string? From, string? To);

    public static DocHistory Entry(string collection, string id, string action, string? oldJson, string? newJson, string? by, DateTime at) => new()
    {
        Collection = collection,
        DocId = id,
        ProjectId = ProjectOf(collection, id, newJson) ?? ProjectOf(collection, id, oldJson),
        Action = action,
        OldJson = oldJson,
        NewJson = newJson,
        ChangedBy = by,
        ChangedAt = at,
    };

    /// <summary>The project a record belongs to: projects and plans are keyed by project; others carry projectId.</summary>
    public static string? ProjectOf(string collection, string id, string? json)
    {
        if (collection is "projects" or "plans") return id;
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonNode.Parse(json) is JsonObject o && o["projectId"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length <= 200 ? s : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// What changed between two versions of a record, field by field. Lists of items that carry an
    /// "id" (activities, deliverables, files) are compared item by item, so one changed activity
    /// shows as one line instead of the whole work plan.
    /// </summary>
    public static List<Change> Diff(string? oldJson, string? newJson, int max = 60)
    {
        var acc = new List<Change>();
        Walk(Parse(oldJson), Parse(newJson), "", 0, acc, max);
        return acc;
    }

    private static JsonNode? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonNode.Parse(json); } catch (JsonException) { return null; }
    }

    private static void Walk(JsonNode? a, JsonNode? b, string path, int depth, List<Change> acc, int max)
    {
        if (acc.Count >= max || JsonNode.DeepEquals(a, b)) return;
        if (a is JsonObject oa && b is JsonObject ob && depth < 5)
        {
            foreach (var key in oa.Select(k => k.Key).Union(ob.Select(k => k.Key)))
                Walk(oa[key], ob[key], path.Length == 0 ? key : path + "." + key, depth + 1, acc, max);
            return;
        }
        if (a is JsonArray xa && b is JsonArray xb && depth < 5 && Keyed(xa) && Keyed(xb))
        {
            var ma = xa.OfType<JsonObject>().GroupBy(Key).ToDictionary(g => g.Key, g => (JsonNode?)g.First());
            var mb = xb.OfType<JsonObject>().GroupBy(Key).ToDictionary(g => g.Key, g => (JsonNode?)g.First());
            foreach (var k in ma.Keys.Union(mb.Keys))
                Walk(ma.GetValueOrDefault(k), mb.GetValueOrDefault(k), $"{path}[{k}]", depth + 1, acc, max);
            return;
        }
        acc.Add(new Change(path.Length == 0 ? "(record)" : path, Short(a), Short(b)));
    }

    private static bool Keyed(JsonArray arr) => arr.Count > 0 && arr.All(n => n is JsonObject o && o["id"] is JsonValue);
    private static string Key(JsonObject o) => o["id"]!.ToJsonString().Trim('"');

    private static string? Short(JsonNode? n)
    {
        if (n is null) return null;
        var s = n is JsonValue v && v.TryGetValue<string>(out var str) ? str : n.ToJsonString();
        return s.Length > 200 ? s[..197] + "…" : s;
    }

    /// <summary>
    /// Adds the history table to a database created before it existed (the server creates its tables
    /// with EnsureCreated, which does not add new tables to an existing database).
    /// </summary>
    public static async Task EnsureSchemaAsync(PmsDbContext db, bool sqlite, CancellationToken ct = default)
    {
        if (sqlite)
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "DocHistory" (
                  "Id" INTEGER NOT NULL CONSTRAINT "PK_DocHistory" PRIMARY KEY AUTOINCREMENT,
                  "Collection" TEXT NOT NULL, "DocId" TEXT NOT NULL, "ProjectId" TEXT NULL, "Action" TEXT NOT NULL,
                  "OldJson" TEXT NULL, "NewJson" TEXT NULL, "ChangedBy" TEXT NULL, "ChangedAt" TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS "IX_DocHistory_Collection_DocId" ON "DocHistory" ("Collection", "DocId");
                CREATE INDEX IF NOT EXISTS "IX_DocHistory_ProjectId" ON "DocHistory" ("ProjectId");
                CREATE INDEX IF NOT EXISTS "IX_DocHistory_ChangedAt" ON "DocHistory" ("ChangedAt");
                """, ct);
        }
        else
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF OBJECT_ID(N'[DocHistory]', N'U') IS NULL
                BEGIN
                  CREATE TABLE [DocHistory] (
                    [Id] bigint IDENTITY(1,1) NOT NULL CONSTRAINT [PK_DocHistory] PRIMARY KEY,
                    [Collection] nvarchar(40) NOT NULL, [DocId] nvarchar(200) NOT NULL, [ProjectId] nvarchar(200) NULL,
                    [Action] nvarchar(20) NOT NULL, [OldJson] nvarchar(max) NULL, [NewJson] nvarchar(max) NULL,
                    [ChangedBy] nvarchar(256) NULL, [ChangedAt] datetime2 NOT NULL);
                  CREATE INDEX [IX_DocHistory_Collection_DocId] ON [DocHistory] ([Collection], [DocId]);
                  CREATE INDEX [IX_DocHistory_ProjectId] ON [DocHistory] ([ProjectId]);
                  CREATE INDEX [IX_DocHistory_ChangedAt] ON [DocHistory] ([ChangedAt]);
                END
                """, ct);
        }
    }
}
