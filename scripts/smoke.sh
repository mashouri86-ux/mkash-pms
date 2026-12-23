#!/usr/bin/env bash
# End-to-end check against a running Tamkeen in Development mode (test sign-in, seeded data).
set -uo pipefail
BASE=${BASE:-http://localhost:5173}
pass=0; fail=0
ok()  { echo "✓ $1"; pass=$((pass+1)); }
bad() { echo "✗ $1"; fail=$((fail+1)); }
check() { if eval "$2"; then ok "$1"; else bad "$1"; fi; }
J=/tmp/smoke; mkdir -p $J; rm -f $J/*
owner=$J/owner.txt; other=$J/other.txt
signin() { curl -s -o /dev/null -c "$2" -d "email=$1" -d "returnUrl=/" "$BASE/signin"; }
as() { local jar=$1; shift; curl -s -b "$jar" "$@"; }
code() { local jar=$1; shift; curl -s -o /dev/null -w "%{http_code}" -b "$jar" "$@"; }

for i in $(seq 1 60); do curl -sf "$BASE/api/health" >/dev/null && break; sleep 2; done
check "Server is up" '[ "$(curl -s -o /dev/null -w %{http_code} $BASE/api/health)" = 200 ]'
check "Pages need sign-in (redirect to /signin)" '[ "$(curl -s -o /dev/null -w %{redirect_url} $BASE/)" != "" ]'
check "Data needs sign-in (401)" '[ "$(curl -s -o /dev/null -w %{http_code} $BASE/api/docs/projects)" = 401 ]'

signin owner@example.org $owner
signin someone@example.org $other
check "First person to sign in is the owner" '[ "$(as $owner $BASE/api/me | jq -r .isOwner)" = true ]'
check "Second person is not" '[ "$(as $other $BASE/api/me | jq -r .isOwner)" = false ]'
check "Dashboard page is served with the system data layer" 'as $owner $BASE/ > $J/index.html && grep -q "system/claude-shim.js" $J/index.html'
check "Dashboard data files are served" '[ "$(code $owner $BASE/data/kpis.json)" = 200 ]'
check "KPI list follows the Nov 2026 KPI presentation (19 national, 13 ministry + 4 proposed)" '[ "$(as $owner $BASE/data/kpis.json | jq -c "[(.strategic|length),(.ministry|length),([.ministry[]|select(.proposed)]|length)]")" = "[19,17,4]" ]'
check "Seeded KPI values come from the presentation (volunteering 143 in 2023)" '[ "$(as $owner $BASE/api/docs/kpis | jq -r ".docs[]|select(.id==\"SD.5.K.1\")|.data|\"\(.current) \(.curYear) \(.src)\"")" = "143 2023 kpi-deck-2026-11" ]'
check "Change requests list loads (not confused with live updates)" '[ "$(as $owner $BASE/api/docs/changes | jq ".docs | type")" = "\"array\"" ]'
check "57 projects loaded (50 active + archived/merged)" '[ "$(as $owner $BASE/api/docs/projects | jq ".docs | length")" = 57 ]'
check "55 work plans loaded" '[ "$(as $owner $BASE/api/docs/plans | jq ".docs | length")" = 55 ]'
check "No PMO officer field in projects" '[ "$(as $owner $BASE/api/docs/projects | jq "[.docs[].data | select(has(\"pmoFocal\"))] | length")" = 0 ]'

T0=$(as $owner $BASE/api/docs/risks | jq .now)
check "Someone not added to Tamkeen gets no data (403)" '[ "$(code $other $BASE/api/docs/projects)" = 403 ]'
check "...and is told they are not registered" '[ "$(as $other $BASE/api/me | jq -r .registered)" = false ]'
check "Owner adds them to the directory" '[ "$(code $owner -X PUT -H "Content-Type: application/json" -d "{\"email\":\"Someone@Example.org\",\"name\":\"Someone\"}" $BASE/api/docs/directory/d-someone)" = 204 ]'
check "Once added, they get data" '[ "$(code $other $BASE/api/docs/projects)" = 200 ] && [ "$(as $other $BASE/api/me | jq -r .registered)" = true ]'
check "A registered user who manages no project can't add a risk to one" '[ "$(code $other -X PUT -H "Content-Type: application/json" -d "{\"projectId\":\"x\",\"title\":\"Test risk\"}" $BASE/api/docs/risks/r-smoke)" = 403 ]'
check "Owner (PMO) can add a risk" '[ "$(code $owner -X PUT -H "Content-Type: application/json" -d "{\"projectId\":\"x\",\"title\":\"Test risk\"}" $BASE/api/docs/risks/r-smoke)" = 204 ]'
check "Live updates report the new risk" '[ "$(as $owner "$BASE/api/sync?since=$T0" | jq "[.changes[] | select(.id==\"r-smoke\")] | length")" -ge 1 ]'
check "Non-PMO cannot change the access list" '[ "$(code $other -X PUT -H "Content-Type: application/json" -d "{\"email\":\"x@y.z\",\"role\":\"pmo\"}" $BASE/api/docs/access/a-x)" = 403 ]'
check "Owner can add a PMO user" '[ "$(code $owner -X PUT -H "Content-Type: application/json" -d "{\"email\":\"someone@example.org\",\"name\":\"Someone\",\"role\":\"pmo\"}" $BASE/api/docs/access/a-someone)" = 204 ]'
check "That PMO user can now edit KPI values" '[ "$(code $other -X PUT -H "Content-Type: application/json" -d "{\"current\":5}" $BASE/api/docs/kpis/SD.1.K.1)" = 204 ]'
check "Names resolve from the access list" '[ "$(as $owner -X POST -H "Content-Type: application/json" -d "{\"ids\":[\"someone@example.org\"]}" $BASE/api/profiles | jq -r ".[\"someone@example.org\"].name")" = Someone ]'

printf '%%PDF-1.4 smoke test file' > $J/proof.pdf
up=$(as $other -F "file=@$J/proof.pdf;type=application/pdf" -F "type=application/pdf" $BASE/api/assets)
id=$(echo "$up" | jq -r .id)
check "Proof of completion uploads" '[ -n "$id" ] && [ "$id" != null ]'
check "Uploaded file downloads unchanged" 'as $owner $BASE/_blob/$id | cmp -s - $J/proof.pdf'
check "Unsupported file types are refused" '[ "$(code $other -F "file=@$J/proof.pdf;filename=x.exe" $BASE/api/assets)" = 400 ]'

# ---------------- governance rules (approved Nov 2026) ----------------
pm=$J/pm.txt; lead=$J/lead.txt; cover=$J/cover.txt
H='Content-Type: application/json'
put() { local jar=$1 path=$2 body=$3; code $jar -X PUT -H "$H" --data-binary "$body" "$BASE/api/docs/$path"; }
PROJ=$(as $owner $BASE/api/docs/projects)
P1=$(echo "$PROJ" | jq -r '.docs[] | select(.data.code=="1.1.1") | .id')
P2=$(echo "$PROJ" | jq -r '.docs[] | select(.data.code=="1.1.3") | .id')
put $owner directory/d-pm '{"email":"pm@example.org","name":"مريم المالكي"}' >/dev/null
put $owner access/a-lead '{"email":"lead@example.org","name":"Lead","role":"lead","lead":"الدكتورة شريفة العمادي"}' >/dev/null
put $owner directory/d-cover '{"email":"cover@example.org","name":"Cover Person"}' >/dev/null
signin pm@example.org $pm; signin lead@example.org $lead; signin cover@example.org $cover
check "6. A project manager can change their own project" '[ "$(put $pm risks/r-pm1 "{\"projectId\":\"$P1\",\"title\":\"PM risk\",\"probability\":2,\"impact\":2}")" = 204 ]'
check "6. ...but not someone else's project (403)" '[ "$(put $pm risks/r-pm2 "{\"projectId\":\"$P2\",\"title\":\"Not mine\"}")" = 403 ]'
check "6. A sector lead can change a project in their sector" '[ "$(put $lead risks/r-ld1 "{\"projectId\":\"$P1\",\"title\":\"Lead risk\",\"probability\":1,\"impact\":1}")" = 204 ]'
check "6. ...but not a project in another sector (403)" '[ "$(put $lead risks/r-ld2 "{\"projectId\":\"$P2\",\"title\":\"Other sector\"}")" = 403 ]'
check "6. A project manager can't create a new project (403)" '[ "$(put $pm projects/p-new "{\"code\":\"9.9.9\",\"name\":\"x\"}")" = 403 ]'
check "10. A critical risk without owner, mitigation and due date is refused (400)" '[ "$(put $pm risks/r-crit "{\"projectId\":\"$P1\",\"title\":\"Critical\",\"probability\":5,\"impact\":4}")" = 400 ]'
check "10. ...and accepted once they are filled in" '[ "$(put $pm risks/r-crit "{\"projectId\":\"$P1\",\"title\":\"Critical\",\"probability\":5,\"impact\":4,\"owner\":\"PM\",\"mitigation\":\"Weekly review\",\"due\":\"2026-12-31\"}")" = 204 ]'
check "7. A new update can't arrive already approved (403)" '[ "$(put $other updates/u-auto "{\"projectId\":\"$P1\",\"by\":\"someone@example.org\",\"status\":\"approved\"}")" = 403 ]'
check "7. A project manager's update waits for approval" '[ "$(put $pm updates/u-1 "{\"projectId\":\"$P1\",\"by\":\"pm@example.org\",\"at\":\"2026-11-25T08:00:00Z\",\"status\":\"pending\"}")" = 204 ]'
check "7. They can't approve their own update (403)" '[ "$(put $pm updates/u-1 "{\"projectId\":\"$P1\",\"by\":\"pm@example.org\",\"at\":\"2026-11-25T08:00:00Z\",\"status\":\"approved\"}")" = 403 ]'
check "7. The sector lead can approve it" '[ "$(put $lead updates/u-1 "{\"projectId\":\"$P1\",\"by\":\"pm@example.org\",\"at\":\"2026-11-25T08:00:00Z\",\"status\":\"approved\",\"reviewedBy\":\"lead@example.org\"}")" = 204 ]'
check "7. A change request can't be approved by the person who raised it (403)" '[ "$(put $other changes/c-1 "{\"projectId\":\"$P1\",\"createdBy\":\"someone@example.org\",\"status\":\"lead\"}")" = 204 ] && [ "$(put $other changes/c-1 "{\"projectId\":\"$P1\",\"createdBy\":\"someone@example.org\",\"status\":\"pmo\"}")" = 403 ]'
as $owner $BASE/api/docs/plans | jq ".docs[] | select(.id==\"$P1\") | .data" > $J/plan.json
jq '. + {baseline:{at:"2026-11-25T08:00:00Z",by:"owner@example.org",acts:{}}}' $J/plan.json > $J/plan-bl.json
check "8. The PMO can lock a baseline" '[ "$(put $owner plans/$P1 "$(cat $J/plan-bl.json)")" = 204 ]'
check "8. After that the project manager can't move planned dates (403)" '[ "$(put $pm plans/$P1 "$(jq ".acts[0].pe=\"2031-01-01\"" $J/plan-bl.json)")" = 403 ]'
check "8. ...or remove an activity (403)" '[ "$(put $pm plans/$P1 "$(jq "del(.acts[0])" $J/plan-bl.json)")" = 403 ]'
check "8. ...or change the baseline itself (403)" '[ "$(put $pm plans/$P1 "$(jq "del(.baseline)" $J/plan-bl.json)")" = 403 ]'
check "8. ...but can still update progress" '[ "$(put $pm plans/$P1 "$(jq ".acts[0].pr=7" $J/plan-bl.json)")" = 204 ]'
check "3. The PMO publishes a cycle" '[ "$(put $owner cycles/2026-smoke "{\"period\":\"2026-smoke\",\"label\":\"Smoke\"}")" = 204 ]'
check "3. A published cycle is frozen (403)" '[ "$(put $other cycles/2026-smoke "{\"period\":\"2026-smoke\",\"label\":\"Changed\"}")" = 403 ]'
check "3. Submissions for a published cycle are refused (403)" '[ "$(put $pm plans/$P1 "$(jq ".acts[0].pr=7 | .submitted={period:\"2026-smoke\",at:\"2026-11-25T09:00:00Z\",by:\"pm@example.org\"}" $J/plan-bl.json)")" = 403 ]'
check "11. Someone not covering can't change the project (403)" '[ "$(put $cover risks/r-cv "{\"projectId\":\"$P1\",\"title\":\"Cover\"}")" = 403 ]'
check "11. A project manager can't hand their duties to someone (403)" '[ "$(put $pm delegations/dl-pm "{\"kind\":\"pm\",\"from\":\"pm@example.org\",\"to\":\"cover@example.org\",\"projects\":[\"$P1\"],\"start\":\"2020-01-01\",\"end\":\"2099-12-31\"}")" = 403 ]'
check "11. The PMO delegates the project manager's duties" '[ "$(put $owner delegations/dl-pm "{\"kind\":\"pm\",\"from\":\"pm@example.org\",\"to\":\"cover@example.org\",\"projects\":[\"$P1\"],\"start\":\"2020-01-01\",\"end\":\"2099-12-31\"}")" = 204 ]'
check "11. ...and the delegate can now change the project" '[ "$(put $cover risks/r-cv "{\"projectId\":\"$P1\",\"title\":\"Cover\"}")" = 204 ]'
check "11. A sector lead can delegate their own approvals" '[ "$(put $lead delegations/dl-ld "{\"kind\":\"lead\",\"from\":\"lead@example.org\",\"to\":\"cover@example.org\",\"lead\":\"الدكتورة شريفة العمادي\",\"start\":\"2020-01-01\",\"end\":\"2099-12-31\"}")" = 204 ]'
check "9. The PMO names a KPI owner" '[ "$(put $owner kpis/K-SMOKE "{\"target\":10,\"current\":1,\"ownerEmail\":\"pm@example.org\",\"enteredBy\":\"owner@example.org\",\"signoff\":{\"status\":\"pending\"}}")" = 204 ]'
check "9. The KPI owner can update its current value" '[ "$(put $pm kpis/K-SMOKE "{\"target\":10,\"current\":2,\"ownerEmail\":\"pm@example.org\",\"enteredBy\":\"owner@example.org\",\"signoff\":{\"status\":\"pending\"}}")" = 204 ]'
check "9. ...but not its target (403)" '[ "$(put $pm kpis/K-SMOKE "{\"target\":20,\"current\":2,\"ownerEmail\":\"pm@example.org\",\"enteredBy\":\"owner@example.org\",\"signoff\":{\"status\":\"pending\"}}")" = 403 ]'
check "7/9. Whoever entered a baseline can't sign it off (403)" '[ "$(put $other kpis/K-SMOKE "{\"target\":10,\"current\":2,\"ownerEmail\":\"pm@example.org\",\"enteredBy\":\"someone@example.org\",\"signoff\":{\"status\":\"approved\",\"by\":\"someone@example.org\"}}")" = 403 ]'
check "7/9. Another PMO member can" '[ "$(put $other kpis/K-SMOKE "{\"target\":10,\"current\":2,\"ownerEmail\":\"pm@example.org\",\"enteredBy\":\"owner@example.org\",\"signoff\":{\"status\":\"approved\",\"by\":\"someone@example.org\"}}")" = 204 ]'
check "Owner has full authority: approves their own update, changes a published cycle, signs off a KPI they entered" '[ "$(put $owner updates/u-own "{\"projectId\":\"$P1\",\"by\":\"owner@example.org\",\"status\":\"approved\"}")" = 204 ] && [ "$(put $owner cycles/2026-smoke "{\"period\":\"2026-smoke\",\"label\":\"Owner edit\"}")" = 204 ] && [ "$(put $owner kpis/K-OWN "{\"target\":5,\"enteredBy\":\"owner@example.org\",\"signoff\":{\"status\":\"approved\",\"by\":\"owner@example.org\"}}")" = 204 ]'
kped=$J/kped.txt; kped2=$J/kped2.txt; signin wyhmed@msdf.gov.qa $kped
check "KPI editor from the settings (Wided) is registered and can edit KPIs" '[ "$(as $kped $BASE/api/me | jq -r .registered)" = true ] && [ "$(as $kped $BASE/api/me | jq -r .kpiEditor)" = true ]'
check "...and is on the Users list, marked as a KPI editor" '[ "$(as $owner $BASE/api/docs/access | jq "[.docs[].data | select(.email==\"wyhmed@msdf.gov.qa\" and .kpiEditor==true)] | length")" = 1 ]'
check "A KPI editor can change a KPI's target and yearly values" '[ "$(put $kped kpis/K-SMOKE "{\"target\":12,\"current\":2,\"history\":{\"2024\":1.5},\"ownerEmail\":\"pm@example.org\",\"enteredBy\":\"wyhmed@msdf.gov.qa\",\"signoff\":{\"status\":\"pending\"}}")" = 204 ]'
check "...but only the PMO signs off a baseline and target (403)" '[ "$(put $kped kpis/K-SMOKE "{\"target\":12,\"current\":2,\"history\":{\"2024\":1.5},\"ownerEmail\":\"pm@example.org\",\"enteredBy\":\"owner@example.org\",\"signoff\":{\"status\":\"approved\",\"by\":\"wyhmed@msdf.gov.qa\"}}")" = 403 ]'
check "...and can't delete a KPI record (403)" '[ "$(code $kped -X DELETE $BASE/api/docs/kpis/K-SMOKE)" = 403 ]'
put $owner access/a-kped2 '{"email":"kped2@example.org","name":"KPI editor 2","role":"executive"}' >/dev/null
signin kped2@example.org $kped2
check "An executive without the KPI editor tick can't change a target (403)" '[ "$(put $kped2 kpis/K-SMOKE "{\"target\":13,\"current\":2,\"ownerEmail\":\"pm@example.org\",\"signoff\":{\"status\":\"pending\"}}")" = 403 ]'
put $owner access/a-kped2 '{"email":"kped2@example.org","name":"KPI editor 2","role":"executive","kpiEditor":true}' >/dev/null
check "...and can once the PMO ticks Can edit every KPI on the Users page" '[ "$(put $kped2 kpis/K-SMOKE "{\"target\":13,\"current\":2,\"ownerEmail\":\"pm@example.org\",\"signoff\":{\"status\":\"pending\"}}")" = 204 ]'
# ---------------- decisions, meetings and issues (Dec 2026) ----------------
check "Only the PMO records a meeting (PM 403, PMO 204)" '[ "$(put $pm meetings/mt-1 "{\"type\":\"he\",\"date\":\"2027-01-28\"}")" = 403 ] && [ "$(put $owner meetings/mt-1 "{\"type\":\"he\",\"date\":\"2027-01-28\",\"title\":\"Smoke\"}")" = 204 ]'
check "Only the PMO records a decision (PM 403, PMO 204)" '[ "$(put $pm decisions/d-1 "{\"no\":1,\"meetingId\":\"mt-1\",\"text\":\"x\",\"assignedEmail\":\"pm@example.org\",\"status\":\"open\"}")" = 403 ] && [ "$(put $owner decisions/d-1 "{\"no\":1,\"meetingId\":\"mt-1\",\"projectId\":\"$P1\",\"text\":\"Share the design\",\"assignedEmail\":\"pm@example.org\",\"status\":\"open\"}")" = 204 ]'
check "The person a decision is assigned to can add their update" '[ "$(put $pm decisions/d-1 "{\"no\":1,\"meetingId\":\"mt-1\",\"projectId\":\"$P1\",\"text\":\"Share the design\",\"assignedEmail\":\"pm@example.org\",\"status\":\"open\",\"ownerNote\":\"Sent to PSA\",\"ownerDone\":true}")" = 204 ]'
check "...but can't change or close the decision itself (403)" '[ "$(put $pm decisions/d-1 "{\"no\":1,\"meetingId\":\"mt-1\",\"projectId\":\"$P1\",\"text\":\"Share the design\",\"assignedEmail\":\"pm@example.org\",\"status\":\"done\",\"ownerNote\":\"Sent to PSA\",\"ownerDone\":true}")" = 403 ]'
check "Someone else (not the owner, PMO or sector lead) can't add an update to it (403)" '[ "$(put $kped2 decisions/d-1 "{\"no\":1,\"meetingId\":\"mt-1\",\"projectId\":\"$P1\",\"text\":\"Share the design\",\"assignedEmail\":\"pm@example.org\",\"status\":\"open\",\"ownerNote\":\"Not mine\"}")" = 403 ]'
check "A project manager can raise an issue on their project" '[ "$(put $pm issues/i-1 "{\"no\":1,\"projectId\":\"$P1\",\"title\":\"Data late\",\"urgency\":\"high\",\"status\":\"open\",\"raisedAt\":\"2026-12-01\"}")" = 204 ]'
check "...but not on someone else's project (403)" '[ "$(put $pm issues/i-2 "{\"no\":2,\"projectId\":\"$P2\",\"title\":\"Not mine\",\"urgency\":\"low\",\"status\":\"open\"}")" = 403 ]'
check "A sector lead can raise an issue in their sector" '[ "$(put $lead issues/i-3 "{\"no\":3,\"projectId\":\"$P1\",\"title\":\"Lead issue\",\"urgency\":\"medium\",\"status\":\"open\"}")" = 204 ]'
check "Only the PMO escalates an issue to the steering committee (PM 403, PMO 204)" '[ "$(put $pm issues/i-1 "{\"no\":1,\"projectId\":\"$P1\",\"title\":\"Data late\",\"urgency\":\"high\",\"status\":\"open\",\"raisedAt\":\"2026-12-01\",\"steering\":true}")" = 403 ] && [ "$(put $owner issues/i-1 "{\"no\":1,\"projectId\":\"$P1\",\"title\":\"Data late\",\"urgency\":\"high\",\"status\":\"open\",\"raisedAt\":\"2026-12-01\",\"steering\":true}")" = 204 ]'
check "The project manager can still resolve it" '[ "$(put $pm issues/i-1 "{\"no\":1,\"projectId\":\"$P1\",\"title\":\"Data late\",\"urgency\":\"high\",\"status\":\"resolved\",\"raisedAt\":\"2026-12-01\",\"steering\":true,\"resolutionNote\":\"Extract shared\"}")" = 204 ]'
check "Only the PMO deletes a decision (PM 403)" '[ "$(code $pm -X DELETE $BASE/api/docs/decisions/d-1)" = 403 ]'
check "A sector lead can record a decision on a project in their sector" '[ "$(put $lead decisions/d-ld1 "{\"no\":5,\"source\":\"sector\",\"date\":\"2027-01-10\",\"projectId\":\"$P1\",\"text\":\"Sector direction\",\"status\":\"open\"}")" = 204 ]'
check "...and update or close it" '[ "$(put $lead decisions/d-ld1 "{\"no\":5,\"source\":\"sector\",\"date\":\"2027-01-10\",\"projectId\":\"$P1\",\"text\":\"Sector direction\",\"status\":\"done\"}")" = 204 ]'
check "...but not on a project in another sector (403)" '[ "$(put $lead decisions/d-ld2 "{\"no\":6,\"source\":\"sector\",\"projectId\":\"$P2\",\"text\":\"Other sector\",\"status\":\"open\"}")" = 403 ]'
check "...or without a project (403)" '[ "$(put $lead decisions/d-ld3 "{\"no\":7,\"source\":\"sector\",\"text\":\"No project\",\"status\":\"open\"}")" = 403 ]'
check "...or move a PMO decision out of their sector (403)" '[ "$(put $lead decisions/d-ld1 "{\"no\":5,\"source\":\"sector\",\"projectId\":\"$P2\",\"text\":\"Sector direction\",\"status\":\"done\"}")" = 403 ]'
check "...and only the PMO deletes it (403)" '[ "$(code $lead -X DELETE $BASE/api/docs/decisions/d-ld1)" = 403 ]'
check "A sector lead can't record a meeting (403)" '[ "$(put $lead meetings/mt-ld "{\"type\":\"sector\",\"date\":\"2027-01-10\"}")" = 403 ]'


check "Deleting a risk is reported to other screens" '[ "$(code $other -X DELETE $BASE/api/docs/risks/r-smoke)" = 204 ] && [ "$(as $owner "$BASE/api/sync?since=$T0" | jq -r "[.changes[] | select(.id==\"r-smoke\")][-1].deleted")" = true ]'

# ---------------- production readiness ----------------
check "Health check reports the database (for IT monitoring)" '[ "$(curl -s $BASE/health | jq -r .database)" = ok ]'
hdr() { local jar=$1; shift; curl -s -D - -o /dev/null -b "$jar" "$@" | tr -d '\r' | awk -F': ' 'tolower($1)=="x-version"{print $2}'; }
V1=$(hdr $owner -X PUT -H "$H" --data-binary '{"projectId":"x","title":"Versioned"}' $BASE/api/docs/risks/r-ver)
check "Every save returns the record's new version" '[ -n "$V1" ]'
check "The page gets each record's version with the data" '[ "$(as $owner $BASE/api/docs/risks | jq -r ".docs[] | select(.id==\"r-ver\") | .v")" = "$V1" ]'
V2=$(hdr $owner -X PUT -H "$H" -H "If-Match: $V1" --data-binary '{"projectId":"x","title":"Versioned, edited"}' $BASE/api/docs/risks/r-ver)
check "A save based on the latest version goes through" '[ -n "$V2" ] && [ "$V2" != "$V1" ]'
check "A save based on an older version is refused (409), nothing is overwritten" '[ "$(code $owner -X PUT -H "$H" -H "If-Match: $V1" --data-binary "{\"projectId\":\"x\",\"title\":\"Stale\"}" $BASE/api/docs/risks/r-ver)" = 409 ] && [ "$(as $owner $BASE/api/docs/risks | jq -r ".docs[] | select(.id==\"r-ver\") | .data.title")" = "Versioned, edited" ]'
check "...and the refusal carries the current version for the screen" '[ "$(as $owner -X PUT -H "$H" -H "If-Match: $V1" --data-binary "{\"projectId\":\"x\",\"title\":\"Stale\"}" $BASE/api/docs/risks/r-ver | jq -r .current.title)" = "Versioned, edited" ]'
check "A deletion based on an older version is refused (409)" '[ "$(code $owner -X DELETE -H "If-Match: $V1" $BASE/api/docs/risks/r-ver)" = 409 ]'
check "Change history records who changed what, before and after" 'as $owner "$BASE/api/history?collection=risks&docId=r-ver" | jq -e ".items[0].changedBy==\"owner@example.org\" and .items[0].action==\"update\" and (.items[0].changes[] | select(.path==\"title\") | .from==\"Versioned\" and .to==\"Versioned, edited\")" >/dev/null'
check "History lists changes to a project's work plan activity by activity" 'as $owner "$BASE/api/history?collection=plans&projectId=$P1" | jq -e "[.items[].changes[].path | select(test(\"^acts\\\\[\"))] | length > 0" >/dev/null'
check "History records deletions" '[ "$(code $owner -X DELETE -H "If-Match: $V2" $BASE/api/docs/risks/r-ver)" = 204 ] && [ "$(as $owner "$BASE/api/history?collection=risks&docId=r-ver" | jq -r .items[0].action)" = delete ]'
check "Only the PMO can see the change history (403)" '[ "$(code $pm $BASE/api/history)" = 403 ]'
as $owner -o $J/full.zip "$BASE/api/export?files=true"
check "Full backup holds the records and every uploaded file" 'unzip -l $J/full.zip | grep -q "tamkeen-backup.json" && unzip -p $J/full.zip "files/$id" | cmp -s - $J/proof.pdf && unzip -p $J/full.zip files/manifest.json | jq -e "map(.id) | index(\"$id\") != null" >/dev/null'
check "Importing a full backup works and recognises files already there" '[ "$(as $owner -X POST -H "Content-Type: application/zip" --data-binary @$J/full.zip $BASE/api/import | jq -r .imported.files.unchanged)" -ge 1 ]'
check "Importing a records-only JSON file still works" '[ "$(code $owner -X POST -H "$H" --data-binary "{\"collections\":{\"risks\":[{\"id\":\"r-imp\",\"projectId\":\"x\",\"title\":\"Imported\"}]}}" $BASE/api/import)" = 200 ] && [ "$(as $owner "$BASE/api/history?docId=r-imp" | jq -r .items[0].action)" = import ]'
check "System pages are served (data transfer, change history)" '[ "$(code $owner $BASE/system/history.html)" = 200 ] && [ "$(code $owner $BASE/system/import.html)" = 200 ]'

# ---------------- Tamkeen for Microsoft 365 Copilot (MCP, read-only) ----------------
mcp() { local jar=$1; shift; curl -s -b "$jar" -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" -X POST --data-binary "$1" $BASE/mcp; }
check "Copilot endpoint needs sign-in (401)" '[ "$(curl -s -o /dev/null -w %{http_code} -H "Content-Type: application/json" -X POST --data-binary "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}" $BASE/mcp)" = 401 ]'
check "Copilot: MCP handshake" '[ "$(mcp $owner "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"smoke\",\"version\":\"1\"}}}" | jq -r .result.serverInfo.name)" = tamkeen ]'
check "Copilot: notifications get 202 and no body" '[ "$(code $owner -H "Content-Type: application/json" -X POST --data-binary "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}" $BASE/mcp)" = 202 ]'
check "Copilot: six read-only tools" '[ "$(mcp $owner "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}" | jq "[.result.tools[] | select(.annotations.readOnlyHint)] | length")" = 6 ]'
check "Copilot: portfolio summary covers the 50 active projects" '[ "$(mcp $owner "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"tamkeen_portfolio_summary\",\"arguments\":{}}}" | jq .result.structuredContent.total.projects)" = 50 ]'
check "Copilot: a project is found by its code, with a Tamkeen link" 'mcp $owner "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"tamkeen_get_project\",\"arguments\":{\"project\":\"1.1.1\"}}}" | jq -e ".result.structuredContent.project.link | endswith(\"#project/1.1.1\")" >/dev/null'
check "Copilot: a project manager's Copilot sees their projects, not others" 'mcp $pm "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"tamkeen_search_projects\",\"arguments\":{\"limit\":100}}}" | jq -e "(.result.structuredContent.projects | map(.code) | index(\"1.1.1\") != null) and (.result.structuredContent.projects | map(.code) | index(\"1.1.3\") == null)" >/dev/null'
check "Copilot: a sector lead's Copilot gets no KPIs (PMO and executives only)" '[ "$(mcp $lead "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\",\"params\":{\"name\":\"tamkeen_kpis\",\"arguments\":{}}}" | jq .result.isError)" = true ]'
check "Copilot: someone not added to Tamkeen gets nothing (403)" 'signin stranger@example.org $J/stranger.txt; [ "$(code $J/stranger.txt -H "Content-Type: application/json" -X POST --data-binary "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}" $BASE/mcp)" = 403 ]'
check "Copilot: only JSON is accepted (415 otherwise)" '[ "$(code $owner -X POST -d "x=1" $BASE/mcp)" = 415 ]'
check "Copilot preview page is served" '[ "$(code $owner $BASE/system/copilot.html)" = 200 ]'
check "Copilot: GET on the endpoint is refused (no event stream)" '[ "$(code $owner $BASE/mcp)" = 405 ]'

echo "$pass passed, $fail failed"
[ "$fail" = 0 ]
