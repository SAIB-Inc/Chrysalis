#!/usr/bin/env bash
# Packs every src project that declares a PackageId into out/; $1, if given, is the version.
# The README's Packages table lists the same ids (scripts/test_repository_files.py checks it).
set -euo pipefail
mkdir -p out
for proj in src/Chrysalis*/Chrysalis*.csproj; do
  grep -q '<PackageId>' "$proj" || continue
  echo "Packing $proj..."
  dotnet pack "$proj" -c Release -o out ${1:+"-p:Version=$1"}
done
echo "Packed $(ls out/*.nupkg | wc -l) packages:"
ls -la out/*.nupkg
