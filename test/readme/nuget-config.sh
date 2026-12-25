#!/usr/bin/env bash
# Writes a NuGet.Config that serves the packed ids from <packages-dir>, as nuget.org will, and every other id from nuget.org.
# Usage: nuget-config.sh <packages-dir> <version> <out-file>
set -euo pipefail
[ "$#" -eq 3 ] || { printf '%s\n' 'Usage: nuget-config.sh <packages-dir> <version> <out-file>' >&2; exit 2; }
{
  printf '%s\n' '<?xml version="1.0" encoding="utf-8"?>' '<configuration>' '  <packageSources>' '    <clear />'
  printf '    <add key="packed" value="%s" />\n' "$1"
  printf '%s\n' '    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />' '  </packageSources>' '  <packageSourceMapping>' '    <packageSource key="packed">'
  for f in "$1"/*.nupkg; do
    printf '      <package pattern="%s" />\n' "$(basename "$f" ".$2.nupkg")"
  done
  printf '%s\n' '    </packageSource>' '    <packageSource key="nuget.org">' '      <package pattern="*" />' '    </packageSource>' '  </packageSourceMapping>' '</configuration>'
} > "$3"
[ "$(grep -c '<package pattern="Chrysalis' "$3")" -eq 12 ]
