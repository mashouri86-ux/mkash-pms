# Roles and permissions

Each person has exactly one role, set on the **Users** page. The server enforces sign-in and PMO-only changes (users, roles, settings, KPI values); the screens show each role only its own pages and projects. See [architecture.md](architecture.md#permissions).

| Page | PMO | Executive | Sector lead | Project manager |
|---|:-:|:-:|:-:|:-:|
| Home (strategy roadmap) | ✓ | ✓ | ✓ | ✓ |
| Overview | ✓ | | ✓ | ✓ |
| Leadership | ✓ | ✓ | ✓ | |
| KPIs | ✓ | ✓ | | |
| Projects | ✓ (all) | ✓ (all) | ✓ (their sector) | ✓ (their projects) |
| Work plan | ✓ | | ✓ | ✓ |
| Progress updates | ✓ | | ✓ | ✓ |
| Approvals | ✓ | | ✓ | ✓ |
| Change requests | ✓ | | | ✓ |
| Risks | ✓ | | ✓ | ✓ |
| Timeline | ✓ | ✓ | ✓ | ✓ |
| Data (import/export) | ✓ | | | |
| Users | ✓ | | | |

**Executives** never see overdue-activity counts or states, and always see approved figures.

**Sector leads** are linked to projects by the lead name on the project (for example `مها العطية`). They approve their projects' updates, change requests (first step) and closures. When a project's lead has no account, the PMO approves instead.

**Project managers** edit only the projects assigned to them. Their changes wait for approval. PMO members' own changes also go for approval (no self-approval).

## Workflows

**Progress update:** manager changes an activity → *Pending* → sector lead or PMO approves (approved values updated) or returns (live value reset to the approved value).

**Change request (NDS3):** manager drafts → submit (code generated as `Type.Initiative.Entity.DDMMYY`) → sector lead → PMO → *With NPC* → PMO records the NPC decision:
- **Approved** applies the change to the project (name, description, manager, initiative, budget, dates, new project, or archive).
- **Rejected** leaves the project unchanged.
- **More information** returns the request to the manager.

**Project closure:** manager requests closure with a summary (one deliverable per work package) → sector lead accepts each deliverable → approve. The project becomes **Closed** and is locked from editing.

## Who can get in
Only people added to Tamkeen get any data. That means an owner, anyone on the Users list (PMO, sector lead or executive), anyone in the directory, and project managers in the PM roster. Anyone else can sign in but only sees "This email isn't registered in Tamkeen". The server refuses them all data, files and documents.

**Test link (Codespace).** Port 5173 is set to **Public**, so the link opens on any device without a GitHub account. The test sign-in asks only for an email. Anyone who has the link and knows a registered email can therefore sign in as that person. Keep the test link for test data and trusted testers. Production uses Microsoft sign-in (Entra ID).

**After the Codespace restarts**, GitHub resets the port to Private, so only the owner can open the link. To reopen it to colleagues: Ports tab → right-click 5173 → Port Visibility → Public. The first time someone opens the link, GitHub shows a "You are about to access a development port" page; they tap **Continue**.

## Permissions enforced by the server (from 25 Nov 2026)
| Who | Can change |
|---|---|
| Owner / PMO | Everything, on every project ("super users"); users, settings, KPIs, baselines, published cycles, delegations |
| Owner (full authority, Dec 2026) | Everything the PMO can do, plus approving their own items; no governance rule blocks the owner. Changes stay in the history |
| Head of the PMO | As PMO, plus KPI sign-off and the escalated-items list |
| Project manager | Their own projects (and any they cover for through a delegation) |
| Sector lead | Projects in their sector: approvals, risks, closure decisions; can delegate their own approvals |
| KPI owner | The current value of the KPIs they own |
| Decision owner (the person a decision is assigned to) | Their own update on that decision, and "done on my side"; the PMO records, edits and closes decisions and meetings |
| Project manager, sector lead | Issues on the projects they manage or lead; only the PMO escalates an issue to the steering committee |
| Sector lead | Decisions on projects in their own sector (record, edit, close; not delete); meetings stay with the PMO |
| KPI editor (`kpiEditor` on their Users record, or listed in `Pms:KpiEditors`) | Every KPI: yearly values, baseline, current value, target, unit, notes and owner. A changed baseline or target goes back to the head of the PMO for sign-off; a KPI editor who is not PMO can't sign off |
| Executive | Nothing (read-only) |

Nobody can approve their own submission. See business-rules.md → Governance rules.
