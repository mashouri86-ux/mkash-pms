# Business rules

These rules are ported line by line from the prototype. `GoldenTests` proves the .NET version gives the same figures.

## Activities
- **Done** when progress is 100%, or when the activity is marked done with progress above 0%. Marked done at 0% does **not** count as done.
- **Overdue** when the planned end has passed and the activity is not done. This is calculated, never stored.
- **Planned % at a date:** 0 before the planned start, 100 after the planned end, and a straight line in between.

## Project progress (two views; the PMO chooses in Administration)
- **Average % complete:** the mean of activity progress. Planned is the mean of activity planned %.
- **Weighted by phase:**
  1. Remove exact duplicate activities (same title, start and end).
  2. Work-package progress is the duration-weighted mean of its activities.
  3. Each work package belongs to a phase (Initiation, Procurement, Execution, Launch, Closure). The phase comes from keywords in its name, or from a PMO override.
  4. Phase weights come from the project-type template, rescaled over the phases that are present. Within a phase, packages share the weight by planned span.
  5. The project type (Study, Policy, Build, Program) is detected from the name or set by the PMO.

| Type | Initiation | Procurement | Execution | Launch | Closure |
|---|--:|--:|--:|--:|--:|
| Study | 10 | 15 | 50 | 15 | 10 |
| Policy | 10 | 10 | 35 | 35 | 10 |
| Build | 10 | 20 | 45 | 15 | 10 |
| Program | 10 | 15 | 50 | 15 | 10 |

- A project with no activities uses its manual progress, and planned % from its start and end dates.
- Completed and Closed projects count planned as 100%.

## Status
Variance = progress − planned.
- **Completed** when progress ≥ 99.5%.
- **On track** when variance ≥ −5.
- **At risk** when variance ≥ −15.
- **Delayed** otherwise.
- **Not started** (لم يبدأ بعد) when progress is 0% and the start date hasn't been reached yet. The start date is the project's own, or else its earliest activity's. A project with no dates yet also counts as not started. A project still at 0% after its start date keeps its band (usually Delayed), so late starters stay red and are still escalated (PMO decision, Dec 2026).
- A stored status (On hold, Completed, Closed, Cancelled) always wins.

## System owner (Dec 2026)
The system owner has full authority: no PMO-only, project-scope, self-approval, frozen-cycle or baseline rule applies to them, on the screens or on the server. They can approve their own updates, change requests, closures, recovery plans and KPI sign-offs. Everything they do is still recorded in the change history under their email. Owners are listed in `Pms:Owners` (mashouri@msdf.gov.qa); on a test system the first person to sign in is also an owner. While the owner tests the system as another user, that user's rules apply.

## KPIs
- **KPI list** (Dec 2026): from the PMO's presentation «مؤشرات الأداء الاستراتيجية والوزارية» (Nov 2026 working draft): 19 national (NPC) KPIs and 13 ministry KPIs plus 4 proposed ones. Each KPI carries its indicator card (definition, formula, data source, owner, frequency) and a data status: available, partial or not yet. Ministry KPIs keep the project links of the matching KPI in the strategy annex. The values (baselines, 2030 targets, latest values and yearly series) wait for the head of the PMO's sign-off.
- When the server starts with seeding on, it brings in updated KPI values once: KPIs nobody has edited take the new values; KPIs a person has edited keep their values and only get the fields that are still empty.
- Delivery = impact-weighted progress of linked projects (high 3, medium 2, low 1; Ministry KPIs use 1 for all).
- Closed and completed projects count as 100%.
- Status uses the same bands. It is Completed when every linked project is done.
- Achievement = (current − baseline) ÷ (target − baseline), shown when the values exist.
- **KPI editors** (Dec 2026) can change every KPI: yearly values, baseline, current value and target. The PMO and owners always can; anyone else needs **Can edit every KPI** ticked on the Users page or to be listed in `Pms:KpiEditors` (Wided, `wyhmed@msdf.gov.qa`). A changed baseline or target goes back to the head of the PMO for sign-off, and only the PMO signs off.

## Update cycle and reports
- Managers update **bi-weekly** by default. Cycles run Sunday to the second Saturday, counted from Sunday 5 January 2025. The PMO can switch to monthly or quarterly.
- Reports can be bi-weekly, monthly, quarterly or yearly, for the current period or any earlier one.

## Attachments (everywhere in Tamkeen)
- Accepted types: **PDF, Word (.doc/.docx), Excel (.xls/.xlsx/.xlsm) and images (PNG/JPG)**, up to 20 MB each. The server refuses anything else.
- At most **3 files** per place:
  - per activity (proof of completion);
  - per change-request attachment type (updated charter, filled template);
  - per closure request.
- Every file name in Tamkeen opens the file directly, including on items in Approvals. When proof of completion is **returned**, the project manager can attach more files right from the returned item, up to the limit of 3.

## Change requests
- **Requester** (field 1.3) defaults to the project's **project manager**. It can be switched to any member of the PMO team from the Users list.
- Two attachment slots, each up to 3 files:
  - **Updated project charter**;
  - **Filled change request template (Excel)**, which the NPC asks for.
- When a request is returned, the approvals item shows who returned it and links to its attachments.

## Who is recorded
Approvals, returns and submissions record the person who did them. When the owner previews the system as someone else (⇄ Switch user), actions are recorded under that person, the same as if they had signed in.

## Governance rules (approved by the PMO, 25 Nov 2026)
Every rule below is checked by the server on each save, not only on screen.

| # | Rule | Details |
|---|---|---|
| 1 | Approval deadlines | Sector lead: 5 working days. PMO: 3 working days. Working days are Sunday to Thursday. Pending items show their age and turn amber past the deadline. After 10 working days they are escalated to the head of the PMO (Approvals page, bell, Leadership "Awaiting decision" tile). All four numbers and the head of the PMO are set on the Users page. |
| 3 | Cycle cut-off and freeze | Submissions are due a set number of days before the cycle ends (default 2); later ones are marked **late**. The PMO publishes each cycle from the Updates page. Its figures are frozen (stored in `cycles`), the cycle closes for submissions, and Leadership shows the last published figures beside the live ones. A published cycle can't be changed. |
| 4 | Red-project escalation | A project that is red in the last two published cycles appears on Leadership under **Steering committee**. Its project manager must submit a recovery plan (actions, back-on-track date, support needed), and the PMO accepts or returns it. |
| 5 | Email/Teams reminders | Deferred until the system moves to ministry servers (needs Microsoft 365 permission). |
| 6 | Server-side permissions | People change only projects they manage, lead or cover for. PMO members are super users and can do everything a project manager can, on every project. Executives only read. |
| 7 | No self-approval | Nobody approves or returns their own update, change request, closure, recovery plan or KPI baseline. PMO members' own changes also go for approval (to the sector lead or another PMO member). The system owner (`Pms:Owners`, mashouri@msdf.gov.qa) is exempt (Dec 2026). |
| 8 | Locked baselines | The PMO locks a project's plan as its baseline (one project at a time, or all at once from the Updates page). After that, project managers update progress but can't change planned dates or add or remove activities. Dates change through an approved change request, after which the PMO re-baselines with a reason. Every earlier baseline is kept. |
| 9 | KPI sign-off and owners | The PMO enters baselines and targets. The head of the PMO signs them off, but not the person who entered them. Changing them later needs a new sign-off. Each KPI has a named owner, who updates its current value quarterly (flagged when more than 92 days old) and can open the KPIs page for their own KPIs. |
| 10 | Critical risks | A risk scoring 15 or more (probability × impact) must have an owner, a mitigation and a due date before it can be saved. |
| 11 | Delegation | A sector lead can delegate their own approvals for a period (Approvals page). The PMO can delegate a project manager's duties or a lead's approvals (Users page). The delegate gets the same rights for the period only, and everything is recorded under their own name. |

Evidence (proof of completion) stays optional: it is encouraged, never required to mark an activity done.

## KPI values by year
Each KPI keeps its actual values by year (`history` in its KPI record, for example `{"2019": 2.62, "2020": 2.48}`). The KPIs page shows them from 2019 to the latest year with data: a small trend line in the table and, when a KPI is opened, the actual trend chart with each year's change from the year before. A change is green when it moves towards the target and red when it moves away (`better`: `up` or `down`); without a direction it is grey. The PMO enters the values in **Edit KPI → Values by year**, and a KPI's named owner can update them with its current value. The first values (14 national KPIs, 2006–2024) come from the presentation "مؤشرات الأداء المرتبطة بالمشاريع الاستراتيجية" of 26 July 2026 and are loaded with the starting data (`database/seed/docs/kpis.json`).

## Budget
Screens, charts and reports show **actual spend**, not the approved budget. The budget stays in the stored project records (and in the change-request form, which follows the NPC template), but is no longer shown or exported. Until actual spend is entered on a project, money figures show "—".

## Delivery forecast (Leadership S-curve)
The Leadership page's S-curve adds a dashed line that carries the last six months' pace forward and shows when delivery would finish at that pace, against the plan's end date. Progress six months ago is estimated from the activities: a completed activity counts from its finish date, and one in progress is taken to have moved evenly since its start. Beyond 2040 the date is shown as "after 2040". In Arabic, time runs right to left.

## Status report (executive brief)
The downloadable status report (Leadership → report; bi-weekly, monthly, quarterly or yearly) is an executive brief, approved Dec 2026. It covers the projects in the dashboard's current filters, and its figures are as of today.
- **Page 1:** a paragraph stating where the portfolio stands (actual vs planned, variance in points, delayed and at-risk counts, the sector outcome furthest behind, and the forecast completion), five key figures, the status mix, the S-curve with forecast (same method as the Leadership page; right to left in Arabic), and the sector outcomes, furthest behind plan first.
- **Page 2:** the 8 projects furthest behind plan, results by national lead, and what is needed from leadership (items waiting for a decision, recovery plans, periodic updates).
- **Then:** each national lead's projects, leads furthest behind plan first and projects furthest behind within each lead; projects with no national lead come last.
It prints on A4 with page numbers; open the downloaded file in a browser and print to PDF.

## KPI report
The report form also offers a KPI report (Dec 2026), also from the KPIs page: strategic and ministry KPIs together, or one set only. It covers the KPIs the reader can see; project filters don't apply.
- **Page 1:** a paragraph per KPI set (delivery of linked projects against plan, on track and needing attention, baselines and targets set and signed off, KPIs whose latest value is moving away from target), five key figures, the KPI status mix, a summary by KPI set and the sector outcomes, furthest behind plan first.
- **Page 2:** up to 12 KPIs needing attention (latest value moving away from target first, then linked projects furthest behind plan), and data completeness (no baseline or target, awaiting sign-off, no actual values, no data owner, quarterly update due, not linked to projects).
- **Then:** every KPI by set and sector outcome: baseline, latest actual value (from the yearly values or the current value) with its year, target, progress toward target = (latest − baseline) ÷ (target − baseline), delivery of linked projects, status and sign-off.

## Decisions, meetings and minutes (Dec 2026)
- **Decisions** record each direction from Her Excellency, the steering committee or a PMO review: the meeting, project (optional), type, the decision itself, who it is assigned to, the due date and a follow-up officer.
- A decision that needs a change request links to it; its stage then follows the change request: recorded → change request raised → approved by the NPC → reflected in Nafeth (ticked by the PMO; Tamkeen has no connection to Nafeth) → done.
- The PMO records, edits, closes or deletes decisions on any project, and records meetings. **Sector leads** record, edit and close decisions on projects in their own sector (including sector meetings), but can't delete them or record meetings. The person a decision is assigned to may add their own update and mark it "done on my side"; whoever recorded it confirms and closes it. The server enforces all of this.
- A decision is **overdue** when its due date has passed and it is not done or cancelled.
- Everyone sees the decisions on projects they can see, and those assigned to them; the PMO and executives see all.
- **Meetings** hold the date, type, title, place, attendees and a summary. **Minutes** (A4, Arabic or English) list the meeting's decisions and the follow-up of open decisions from earlier meetings, with "prepared by" and "approved by" lines.

## Issue register (Dec 2026)
- An **issue** is a problem already blocking a project (a risk is one that might happen). Project managers raise issues on their projects, sector leads in their sector, the PMO on any project.
- Issues escalate automatically by **urgency**, counted in working days (Sunday to Thursday) from the date raised while the issue is open:

| Urgency | To the sector lead after | To the head of the PMO after |
|---|---|---|
| High | 2 working days | 5 working days |
| Medium | 3 working days | 6 working days |
| Low | 5 working days | 10 working days |

- Only the PMO escalates an issue further, to the steering committee (enforced by the server), or records it as a decision.
- Resolving an issue needs a note on how it was resolved.
