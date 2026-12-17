#!/usr/bin/env bash
# Builds the Copilot agent package (tamkeen-copilot.zip) from copilot/appPackage and an env file.
# Usage: copilot/build-package.sh copilot/env.ministry   (copy env.example and fill it in first)
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
env=${1:?Usage: build-package.sh <env file>}
set -a; . "$env"; set +a
for v in TAMKEEN_URL TAMKEEN_HOST TAMKEEN_AGENT_APP_ID TAMKEEN_SSO_AUTH_ID; do
  [ -n "${!v:-}" ] || { echo "Missing $v in $env"; exit 1; }
done
out=$(mktemp -d)
for f in manifest.json declarativeAgent.json ai-plugin.json; do
  sed -e "s|\${{TAMKEEN_URL}}|$TAMKEEN_URL|g" -e "s|\${{TAMKEEN_HOST}}|$TAMKEEN_HOST|g" \
      -e "s|\${{TAMKEEN_AGENT_APP_ID}}|$TAMKEEN_AGENT_APP_ID|g" -e "s|\${{TAMKEEN_SSO_AUTH_ID}}|$TAMKEEN_SSO_AUTH_ID|g" \
      "$here/appPackage/$f" > "$out/$f"
done
cp "$here/appPackage/color.png" "$here/appPackage/outline.png" "$out/"
if grep -q '\${{' "$out"/*.json; then echo "Some placeholders weren't filled in:"; grep -n '\${{' "$out"/*.json; exit 1; fi
(cd "$out" && zip -q -r "$here/tamkeen-copilot.zip" .)
echo "Built $here/tamkeen-copilot.zip"
