#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/reactifact-templates.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT
FEED="$WORK/feed"
HIVE="$WORK/hive"
mkdir -p "$FEED" "$HIVE"

for project in Reactifact Reactifact.AI Reactifact.Generators Reactifact.Hosting \
  Reactifact.AspNetCore Reactifact.AspNetCore.Dashboard Reactifact.Templates; do
  timeout 120 dotnet pack "$ROOT/src/$project/$project.csproj" -c Release -o "$FEED" \
    --no-restore --nologo >/dev/null
done

timeout 120 dotnet new install "$FEED"/Reactifact.Templates.*.nupkg --force \
  --debug:custom-hive "$HIVE" >/dev/null
timeout 120 dotnet new reactifact-agent -n SmokeAgent -o "$WORK/SmokeAgent" \
  --debug:custom-hive "$HIVE" >/dev/null
timeout 120 dotnet new reactifact-web -n SmokeWeb -o "$WORK/SmokeWeb" \
  --debug:custom-hive "$HIVE" >/dev/null

timeout 180 dotnet restore "$WORK/SmokeAgent/SmokeAgent.csproj" --source "$FEED" --ignore-failed-sources >/dev/null
timeout 180 dotnet build "$WORK/SmokeAgent/SmokeAgent.csproj" -c Release --no-restore --nologo >/dev/null
AGENT_OUT="$(timeout 120 dotnet run --project "$WORK/SmokeAgent/SmokeAgent.csproj" -c Release --no-build)"
echo "$AGENT_OUT" | grep -q "Reactifact received:"

timeout 180 dotnet restore "$WORK/SmokeWeb/SmokeWeb.csproj" --source "$FEED" --ignore-failed-sources >/dev/null
timeout 180 dotnet build "$WORK/SmokeWeb/SmokeWeb.csproj" -c Release --no-restore --nologo >/dev/null

echo "template smoke ok: $(echo "$AGENT_OUT" | head -n 1)"
