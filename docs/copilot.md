# Tamkeen for Microsoft 365 Copilot

Tamkeen can answer questions inside the ministry's Microsoft 365 Copilot (Teams, Outlook, Word, PowerPoint, Excel and the Copilot app). People ask in Arabic or English, for example:

- «ما وضع مشاريع المحفظة مقابل الخطة؟ وأي نتيجة قطاعية هي الأكثر تأخرًا؟»
- «ما الذي ينتظر الاعتماد في تمكين؟»
- "Give me a brief on project 2.2.1 with its overdue activities and risks."
- "Draft an email to the national leads about their projects furthest behind plan." (Outlook)
- "Write the bi-weekly status report from Tamkeen." (Word)

## What it can and can't do

| | |
|---|---|
| **Read-only** | Copilot can read Tamkeen but can't change anything. Updates, approvals, change requests and closures stay in Tamkeen. |
| **Same access as the screens** | Every answer is limited to what the signed-in person sees in Tamkeen: the PMO and executives see the whole portfolio, sector leads their sector, project managers their projects. Executives get no overdue-activity details; KPIs are for the PMO and executives. Someone not added to Tamkeen gets nothing. |
| **Same figures as the screens** | Progress, planned %, status and KPI delivery come from Tamkeen's own rules (`MKAsh.Core`), tested against the dashboard's figures. |
| **Single sign-on** | People use their ministry account. Copilot sends Tamkeen a token for that person; there are no extra passwords. |
| **Logged** | Every question Tamkeen answers is logged with the person, the tool and its inputs (log category `Tamkeen.Copilot`). |
| **Off by default** | Nothing changes until IT turns on `Copilot:Enabled`. |

## How it works

```
Person ── Microsoft 365 Copilot ── "Tamkeen" agent
                                     │  HTTPS, Microsoft Entra token for that person
                                     ▼
                          Tamkeen server  /mcp  (Model Context Protocol, read-only)
                                     │  same permission rules as the screens
                                     ▼
                                 Tamkeen database
```

The server offers six read-only tools at `/mcp`:

| Tool | Answers |
|---|---|
| `tamkeen_portfolio_summary` | Overall progress vs plan, status counts, by sector outcome and by sector, the projects furthest behind |
| `tamkeen_search_projects` | Projects by name, code, status, sector, outcome, national lead or project manager |
| `tamkeen_get_project` | One project in full: figures, work packages, overdue and upcoming activities, risks, milestones, items waiting for approval, last update |
| `tamkeen_pending_approvals` | Updates, change requests, closures and recovery plans waiting for a decision, with their age in working days |
| `tamkeen_overdue_activities` | Activities past their planned end and not done (not for executives) |
| `tamkeen_kpis` | Strategic or ministry KPIs: delivery of the linked projects, baseline, target, current and latest values (PMO and executives) |

Answers include a link that opens the project in Tamkeen (`https://<tamkeen>/#project/<code>`).

## Setting it up (IT)

You need: Tamkeen running on HTTPS at an address Microsoft's cloud can reach, an Entra admin, and a Microsoft 365 / Teams admin. Allow about half a day.

### 1. Tamkeen settings

In the server settings (or environment variables, e.g. `Copilot__Enabled=true`):

```json
"Copilot": {
  "Enabled": true,
  "PublicUrl": "https://tamkeen.msdf.gov.qa",
  "Audiences": [ "api://<tamkeen-client-id>", "<application ID URI from step 3>" ]
}
```

- `PublicUrl`: Tamkeen's address as people open it (used in the links in Copilot's answers).
- `Audiences`: the token audiences Tamkeen accepts. Fill in the second one after step 3.

**Network.** Copilot calls `https://<tamkeen>/mcp` from Microsoft's cloud. If Tamkeen is on ministry servers, publish **only `/mcp`** through the ministry's gateway (for example Azure Application Gateway, API Management or a reverse proxy with a public certificate). The rest of Tamkeen can stay internal. On Azure App Service it works as it is.

### 2. Entra app registration (the one Tamkeen already uses for sign-in)

1. **Expose an API** → set the **Application ID URI** to `api://<tamkeen-client-id>` → **Add a scope** `Tamkeen.Read`, *Admins only*, display name "Read Tamkeen for Copilot".
2. **Manifest** → set `"requestedAccessTokenVersion": 2` (in older portals `accessTokenAcceptedVersion`).
3. **Authentication** → **Web** platform → add the redirect URI `https://teams.microsoft.com/api/platform/v1.0/oAuthConsentRedirect`.
4. **Expose an API** → **Add a client application** → `ab3be6b7-f5df-413d-ac2d-abf1e3fd9c0b` (Microsoft's enterprise token store, which gets tokens for Copilot) → tick `Tamkeen.Read`.
5. **API permissions** → grant admin consent.

### 3. Register single sign-on for Copilot

1. Open the Teams developer portal (`https://dev.teams.microsoft.com/tools`) → **Microsoft Entra SSO client ID registration** → **Register client ID**.
2. Fill in: **Base URL** `https://<tamkeen>/mcp`; **Restrict usage by org** to the ministry; **Restrict usage by app** *Any Teams app* (you can tighten this after step 4); **Client ID** the Tamkeen app's client ID; **Scope** `api://<tamkeen-client-id>/Tamkeen.Read`.
3. Save. Note the **Microsoft Entra SSO registration ID** and the **Application ID URI** it shows.
4. Back in Entra, add that Application ID URI to the app's `identifierUris` (use the manifest editor: the UI shows only the first one), and add it to `Copilot:Audiences` in Tamkeen's settings. Restart Tamkeen.

### 4. Build and publish the agent

1. Copy `copilot/env.example` to `copilot/env.ministry` and fill in the address, a new GUID for the app, and the SSO registration ID from step 3.
2. Run `copilot/build-package.sh copilot/env.ministry`. It makes `copilot/tamkeen-copilot.zip`.
3. Recommended: open `copilot/appPackage` in **Microsoft 365 Agents Toolkit** (VS Code) to validate it. If it suggests a newer manifest version, accept it.
4. **Microsoft 365 admin center** → **Settings → Integrated apps** → **Upload custom apps** → upload the zip. Assign it to a pilot group first (for example the PMO), then to everyone who uses Tamkeen.
5. In Copilot, open **Agents → Tamkeen** and try the suggested questions.

### Alternative: Copilot Studio

If the ministry prefers to manage agents in Copilot Studio: create an agent → **Tools → Add a tool → Model Context Protocol** → server URL `https://<tamkeen>/mcp`, authentication **OAuth 2.0** with the Tamkeen app registration (authorization URL `https://login.microsoftonline.com/<tenant>/oauth2/v2.0/authorize`, token URL `https://login.microsoftonline.com/<tenant>/oauth2/v2.0/token`, scope `api://<tamkeen-client-id>/Tamkeen.Read`), add Copilot Studio's redirect URL to the app registration, then publish the agent to Teams and Microsoft 365 Copilot. Paste the instructions from `copilot/appPackage/declarativeAgent.json` into the agent's instructions.

## Copilot preview (before Copilot is connected)

**Data → System tools → Copilot preview** (`/system/copilot.html`) shows exactly what Copilot would get from Tamkeen for the signed-in person: pick one of the example questions, or choose a tool and its details. It shows the person's role and what they can see, the data in readable tables, and the raw data Copilot receives. It works on the test system today and on the ministry's servers once `Copilot:Enabled` is on. To see another role's view on the test system, sign in with that person's email in a private window.

## Testing without Copilot

On a test system (`Auth:Mode=Development`), `/mcp` accepts the test sign-in cookie, and `Copilot:Enabled` is on in `appsettings.Development.json`. `scripts/smoke.sh` checks the handshake, the tools, role limits and refusals. Any MCP client works too, for example the MCP Inspector (`npx @modelcontextprotocol/inspector`) with the test system's cookie.

## Troubleshooting

| What you see | Likely cause |
|---|---|
| Copilot says it can't connect; Tamkeen logs a 401 | The token's audience isn't in `Copilot:Audiences`, or the app doesn't issue v2 tokens (step 2.2). |
| 403 "isn't registered in Tamkeen" | The person isn't on Tamkeen's Users list, directory or PM roster. Add them in Tamkeen. |
| "This account has no role in Tamkeen yet" | They're registered but have no role or projects. Set their role on the Users page. |
| Answers about a project are missing | That person can't see the project in Tamkeen either (another sector or project manager). |
| Copilot never uses the Tamkeen agent | It isn't assigned to that person in the admin center, or they asked in the main Copilot chat instead of the Tamkeen agent. |

## Turning it off

Set `Copilot:Enabled` to `false` and restart Tamkeen; `/mcp` disappears. To remove the agent, block or delete it in **Integrated apps**.
