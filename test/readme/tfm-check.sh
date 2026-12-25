#!/usr/bin/env bash
# For each of the twelve packages, as packed and as patched (a framework-less build/<id>.props moved to build/net11.0/):
# does dotnet add package refuse a net10.0 project with NU1202, which build files does a net11.0 restore take, and does a
# net11.0 program still compile with the umbrella's implicit usings alone?
# Usage: tfm-check.sh <dir holding packed/> <version>
set -uo pipefail
[ "$#" -eq 2 ] || { printf '%s\n' 'Usage: tfm-check.sh <dir holding packed/> <version>' >&2; exit 2; }
here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
t=$1
v=$2
mkdir -p "$t/patched"
for f in "$t"/packed/*.nupkg; do
  n=$(basename "$f")
  id=${n%".$v.nupkg"}
  cp "$f" "$t/patched/$n"
  if unzip -Z1 "$f" | grep -qxF "build/$id.props"; then
    w=$t/work-$id
    mkdir -p "$w/build/net11.0"
    (cd "$w" && unzip -q "$f" "build/$id.props" && mv "build/$id.props" "build/net11.0/$id.props" &&
      zip -q "$t/patched/$n" "build/net11.0/$id.props" && zip -q -d "$t/patched/$n" "build/$id.props") || { echo "patch failed: $id"; exit 1; }
    echo "patched: $id: build/$id.props -> build/net11.0/$id.props"
  fi
done
status=0
for set in packed patched; do
  s=$t/check-$set
  mkdir -p "$s"
  bash "$here/nuget-config.sh" "$t/$set" "$v" "$s/NuGet.Config"
  export NUGET_PACKAGES=$t/global-$set
  for tfm in net10.0 net11.0; do
    d=$s/$tfm
    mkdir -p "$d"
    if [ "$tfm" = net10.0 ]; then
      printf '%s\n' '{ "sdk": { "version": "10.0.100", "rollForward": "latestFeature" } }' > "$d/global.json"
    else
      cp "$here/../../global.json" "$d/global.json"
    fi
    (cd "$d" && dotnet new console -o template --no-restore > /dev/null) || { echo "dotnet new failed in $d"; exit 1; }
    refused=0
    for f in "$t/$set"/*.nupkg; do
      id=$(basename "$f" ".$v.nupkg")
      cp -R "$d/template" "$d/$id"
      out=$(cd "$d/$id" && dotnet add package "$id" --prerelease 2>&1)
      rc=$?
      nu=no
      grep -q 'NU1202' <<<"$out" && { nu=yes; refused=$((refused + 1)); }
      b=$(jq -r --arg k "$id/$v" '[.targets[] | .[$k].build // {} | keys[]] | join(" ")' "$d/$id/obj/project.assets.json" 2>/dev/null)
      printf '%-8s %-8s %-34s add exit %s, NU1202 %-3s, build files: %s\n' "$set" "$tfm" "$id" "$rc" "$nu" "${b:-none}"
    done
    echo "$set $tfm: $refused of 12 refused with NU1202"
    if [ "$set" = patched ] && [ "$tfm" = net10.0 ] && [ "$refused" -ne 12 ]; then status=1; fi
  done
  # The umbrella's usings on net11.0: Mnemonic with no using of its own.
  printf '%s\n' 'Console.WriteLine(typeof(Mnemonic).FullName);' > "$s/net11.0/Chrysalis/Program.cs"
  (cd "$s/net11.0/Chrysalis" && dotnet build -nologo -v q > build.log 2>&1)
  rc=$?
  echo "$set net11.0: a program naming Mnemonic with only the umbrella's implicit usings builds with exit $rc"
  [ "$rc" -eq 0 ] || { sed -n '1,40p' "$s/net11.0/Chrysalis/build.log"; status=1; }
done
exit "$status"
