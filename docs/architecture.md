# Architecture

```
Browser
  web/index.html ─ the dashboard (all pages, charts, workflows, Excel/PDF exports)
  web/system/claude-shim.js ─ the system data layer
        │  same-origin requests with the sign-in cookie
        ▼
MKAsh.Api (ASP.NET Core 10, LTS)
  /signin, /signout ............ Entra ID (production) or the test form (development)
  /api/me, /api/profiles ....... the signed-in account, owner/PMO flags, names
  /api/docs/{collection} ....... list / save / delete records
  /api/sync?since= ............ everything changed since a point in time (live updates, every 4 s)
  /api/assets, /_blob/{id} ..... upload / open files (proof of completion, charters, closure files)
  /api/import, /api/export ..... data transfer; full backup with attachments as a zip (PMO only)
  /api/history ................. change history: who changed what, before and after (PMO only)
  /mcp ......................... Tamkeen for Microsoft 365 Copilot: read-only MCP tools, Entra single sign-on (off unless Copilot:Enabled; see copilot.md)
  /health ...................... health check for IT monitoring (no sign-in)
  static files ................. the dashboard and its data files (kpis.json, roadmap pages, fonts, CR template)
        │
        ▼
SQL Server: Docs (Collection, Id, Json, Version, Deleted, UpdatedBy, UpdatedAt) · Assets (file bytes)
            DocHistory (every save, deletion and import: who, when, before and after)
```

## Why the screens are the dashboard itself

The dashboard already holds every page and workflow the ministry agreed on: progress updates and approvals, change requests through the NPC, closure, KPIs, reports, imports and users. Rewriting them would risk losing features. Instead, the system keeps the screens as they are and replaces only the layer under them: where data is stored, who is signed in, where files go.

The dashboard works with these record collections, and each one is stored in the `Docs` table:
`projects, plans, risks, milestones, evidence, updates, changes, kpis, closures, roles, access, directory, settings, delegations, cycles, recovery`.

## Permissions

| Who | Can |
|---|---|
| Not signed in | Nothing: every page, data call and file requires sign-in |
| Owner (`Pms:Owners`, or on a test system the first person to sign in) | Everything, plus switching user to preview other roles |
| PMO (an `access`/`roles` record with role `pmo`) | Everything a project manager can do, on every project, plus users, roles, settings, baselines, cycles and delegations |
| Project managers and sector leads | Only their own projects or sector (or those delegated to them). The server checks this on every save (`ProjectAccess`, `GovernanceRules`). |
| KPI editors (`kpiEditor: true` on their `access` record, or listed in `Pms:KpiEditors`) | Every KPI record, except signing off a baseline and target (PMO only) |
| Executives | Read only |

See [roles.md](roles.md) and the governance rules in [business-rules.md](business-rules.md).

## Change history (audit trail)
Every save, deletion and import adds a row to `DocHistory` with the collection, record id, project, action, the JSON before and after, who and when. Rows are only added, never changed. The PMO sees it at **Data → System tools → Change history** (`/system/history.html`), filtered by record type, project or person, with each change shown field by field (work plans activity by activity).

## Edit conflicts
Each record carries a version. The screens send the version they last saw with every save (`If-Match`). If someone else saved the record in between, the server writes nothing and answers 409 with the current record; the screen shows the newer version and asks the person to make their change again. Saves without `If-Match` (imports, scripts) are not checked.

## Live updates
Every save stamps the record with a version (UTC ticks). Each open screen asks `/api/sync` every 4 seconds for anything newer, so approvals, comments and uploads appear for everyone without a reload. Deleted records are kept as tombstones so other screens remove them too.
