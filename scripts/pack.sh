#!/usr/bin/env bash
# Packs every src project that declares a PackageId into out/ and runs the install check; $1, if given, is the version.
# The README's Packages table lists the same ids (scripts/test_repository_files.py checks it).
set -euo pipefail
mkdir -p out
rm -f out/*.nupkg
for proj in src/Chrysalis*/Chrysalis*.csproj; do
  grep -q '<PackageId>' "$proj" || continue
  echo "Packing $proj..."
  dotnet pack "$proj" -t:Rebuild,Pack -c Release -o out -p:DebugType=embedded ${GITHUB_ACTIONS:+"-p:ContinuousIntegrationBuild=true"} ${1:+"-p:Version=$1"}
done
echo "Packed $(ls out/*.nupkg | wc -l) packages:"
ls -la out/*.nupkg
python3 scripts/install-check.py out
