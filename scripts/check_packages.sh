#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/reactifact-packages.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT
FEED="$WORK/feed"
mkdir -p "$FEED"

VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/Directory.Build.props" | head -n 1)"
if [[ -z "$VERSION" ]]; then
  echo "error: cannot determine package version from Directory.Build.props" >&2
  exit 1
fi

timeout 240 dotnet pack "$ROOT/Reactifact.slnx" -c Release --no-restore -o "$FEED" --nologo >/dev/null

for package in Reactifact Reactifact.AI Reactifact.Generators Reactifact.Hosting \
  Reactifact.AspNetCore Reactifact.AspNetCore.Dashboard Reactifact.Mcp \
  Reactifact.Mcp.AspNetCore Reactifact.Sqlite Reactifact.Postgres \
  Reactifact.Knowledge Reactifact.Knowledge.Sqlite Reactifact.Knowledge.Postgres \
  Reactifact.Knowledge.AspNetCore Reactifact.Knowledge.Cloud \
  Reactifact.Cli Reactifact.Knowledge.Cli Reactifact.Templates; do
  if ! ls "$FEED/$package".*.nupkg >/dev/null 2>&1; then
    echo "error: package '$package' was not produced in $FEED" >&2
    exit 1
  fi
done

cat >"$WORK/NuGet.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$FEED" />
  </packageSources>
</configuration>
EOF

mkdir -p "$WORK/SmokeMcp"
cat >"$WORK/SmokeMcp/SmokeMcp.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Reactifact" Version="$VERSION" />
    <PackageReference Include="Reactifact.AspNetCore" Version="$VERSION" />
    <PackageReference Include="Reactifact.AspNetCore.Dashboard" Version="$VERSION" />
    <PackageReference Include="Reactifact.Hosting" Version="$VERSION" />
    <PackageReference Include="Reactifact.Mcp.AspNetCore" Version="$VERSION" />
  </ItemGroup>
</Project>
EOF
cat >"$WORK/SmokeMcp/Program.cs" <<'EOF'
using Reactifact.Mcp.AspNetCore;

Console.WriteLine(typeof(McpHttpEndpointOptions).FullName);
EOF

timeout 180 dotnet restore "$WORK/SmokeMcp/SmokeMcp.csproj" --configfile "$WORK/NuGet.config" --nologo >/dev/null
timeout 180 dotnet build "$WORK/SmokeMcp/SmokeMcp.csproj" -c Release --no-restore --nologo >/dev/null
MCP_OUT="$(timeout 120 dotnet run --project "$WORK/SmokeMcp/SmokeMcp.csproj" -c Release --no-build)"
echo "$MCP_OUT" | grep -q "Reactifact.Mcp.AspNetCore.McpHttpEndpointOptions"

(
  cd "$WORK"
  timeout 120 dotnet tool install --tool-path "$WORK/tools" --prerelease Reactifact.Cli >/dev/null
)
CLI_OUT="$(timeout 60 "$WORK/tools/reactifact" --version)"
echo "$CLI_OUT" | grep -q "$VERSION"

echo "package smoke ok: $VERSION (packages + MapMcp consumer + CLI tool)"
