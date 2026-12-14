#!/usr/bin/env bash
# Deterministic optional-package acceptance; no provider calls or publishing.
set -euo pipefail
DOTNET="${DOTNET:-dotnet}"
evolution_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$evolution_root"
evolution_out="$evolution_root/artifacts/evolution-sdk"
mkdir -p "$evolution_out"
"$DOTNET" build tests/Dougong.Evolution.Tests -c Release --nologo
"$DOTNET" test --project tests/Dougong.Evolution.Tests -c Release --no-build
"$DOTNET" run --project samples/evolution-manual -c Release --no-build
"$DOTNET" run --project samples/evolution-auto -c Release
"$DOTNET" run --project samples/auto-harness -c Release
"$DOTNET" run --project samples/auto-harness-lifecycle -c Release
"$DOTNET" pack src/Dougong.Evolution -c Release --no-build -o "$evolution_out" --nologo

evolution_version="$("$DOTNET" msbuild src/Dougong.Evolution -getProperty:Version -nologo)"
evolution_agent_feed="$evolution_root/artifacts/final"
# Prefer the previously packaged core to verify compatibility, without touching that feed.
if [ ! -f "$evolution_agent_feed/Dougong.Agent.$evolution_version.nupkg" ]; then
  "$DOTNET" pack src/Dougong.Agent -c Release --no-build -o "$evolution_out" --nologo
  evolution_agent_feed="$evolution_out"
fi
evolution_global_packages="$("$DOTNET" nuget locals global-packages --list)"
evolution_global_packages="${evolution_global_packages#*: }"
evolution_temp="$(mktemp -d "${TMPDIR:-/tmp}/dougong-evolution-consumer.XXXXXX")"
trap 'rm -rf "$evolution_temp"' EXIT
evolution_consumer="$evolution_root/scripts/fixtures/evolution-package-consumer/evolution-package-consumer.csproj"
evolution_properties=("-p:BaseIntermediateOutputPath=$evolution_temp/obj/" "-p:BaseOutputPath=$evolution_temp/bin/" "-p:RestorePackagesPath=$evolution_temp/packages" "-p:EvolutionPackageVersion=$evolution_version")
# Source specificity prevents a same-version Dougong package in the global cache
# from racing the prior packaged SDK. External packages may use that cache feed.
mkdir -p "$evolution_temp/feed"
cp "$evolution_agent_feed"/*.nupkg "$evolution_temp/feed/"
cp "$evolution_out/Dougong.Evolution.$evolution_version.nupkg" "$evolution_temp/feed/"
python3 - "$evolution_temp" "$evolution_global_packages" <<'PYCONFIG'
import sys
from pathlib import Path
from xml.sax.saxutils import escape
root, cache = sys.argv[1:]
Path(root, "NuGet.Config").write_text(f'''<configuration>
<packageSources><clear/><add key="sdk" value="{escape(root)}/feed"/><add key="external" value="{escape(cache)}"/></packageSources>
<packageSourceMapping><packageSource key="sdk"><package pattern="Dougong.*"/></packageSource><packageSource key="external"><package pattern="*"/></packageSource></packageSourceMapping>
</configuration>''')
PYCONFIG
"$DOTNET" restore "$evolution_consumer" "${evolution_properties[@]}" --configfile "$evolution_temp/NuGet.Config" --nologo
"$DOTNET" run --project "$evolution_consumer" -c Release --no-restore "${evolution_properties[@]}" | tee "$evolution_out/consumer-check.log"

python3 - "$evolution_out" "$evolution_agent_feed" "$evolution_version" <<'PYVERIFY'
import hashlib, json, sys, zipfile
from pathlib import Path
out, prior, version = sys.argv[1:]
consumer = json.loads(Path(out, "consumer-check.log").read_text().strip().splitlines()[-1])
for name, feed in [("Evolution", out), ("Agent", prior)]:
    with zipfile.ZipFile(Path(feed, f"Dougong.{name}.{version}.nupkg")) as package:
        entry = next(n for n in package.namelist() if n.endswith(f"/Dougong.{name}.dll"))
        expected = hashlib.sha256(package.read(entry)).hexdigest().upper()
    if consumer[f"{name}AssemblyHash"] != expected:
        raise SystemExit(f"Consumer loaded unexpected {name} DLL")
print("Package DLL hashes verified, including the selected prior Agent package.")
PYVERIFY
