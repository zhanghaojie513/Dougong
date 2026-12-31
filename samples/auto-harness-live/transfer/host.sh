#!/bin/bash
# Use an isolated copy of the previously restored Desktop fixture. Only the
# host chooses the experimental arm, the SDK binary is the unmodified build.
set -eu
root="${DOUGONG_TRANSFER_ROOT:-$PWD/artifacts/transfer-next}"
test ! -e "$root/seal.json"
src="${DOUGONG_TRANSFER_HOST:-$(cat artifacts/upstream/hostpath39)/host}"
deps="$PWD/artifacts/transfer40/deps"
if ! test -f "$deps/mypy_extensions.py"; then
  uv pip install --target "$deps" mypy-extensions==1.1.0
fi
mkdir -p "$deps/isort-0.0.0.dist-info"
printf 'Metadata-Version: 2.1\nName: isort\nVersion: 0.0.0\n' > "$deps/isort-0.0.0.dist-info/METADATA"
mkdir -p "$root/host"
cp -R "$src"/{Directory.Build.props,Directory.Packages.props,global.json,src} "$root/host/"
file="$root/host/src/DougongDesktop.Framework/ChatEvolution.cs"
sed -i '' 's/new RepositoryRepair(File.ReadAllBytes(file),pin);/new RepositoryRepair(File.ReadAllBytes(file),pin,Environment.GetEnvironmentVariable("DOUGONG_ABLATION_ARM")!="summary");/' "$file"
grep -q DOUGONG_ABLATION_ARM "$file"
echo "<Project/>" > "$root/host/Directory.Build.targets"
dotnet build "$root/host/src/DougongDesktop.AgentHost" --no-restore -c Release
dotnet build samples/auto-harness-live --no-restore -c Release -o "$root/cli"
cp "$root/cli/Dougong.Evolution.dll" "$root/host/src/DougongDesktop.AgentHost/bin/Release/net11.0/"
