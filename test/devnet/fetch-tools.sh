#!/usr/bin/env bash
# Fetches the tools pinned in tools.json into <dir>, one folder per tool, as devnet.sh expects them.
# Needs bash, curl, jq, tar and unzip. Every archive is checked against its SHA-256 before anything is read from it.
set -euo pipefail
[ "$#" -eq 1 ] || { printf '%s\n' 'Usage: fetch-tools.sh <dir>' >&2; exit 2; }
here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
jq -r '.[] | . as $t | .members | to_entries[] | [$t.name, $t.url, $t.sha256, .key, .value] | @tsv' "$here/tools.json" |
  while IFS=$'\t' read -r name url sha member out; do
    archive=$tmp/${url##*/}
    if [ ! -f "$archive" ]; then
      curl -fsSL --retry 3 -o "$archive" "$url"
      printf '%s  %s\n' "$sha" "$archive" | sha256sum -c --quiet -
    fi
    mkdir -p "$1/$name"
    case $archive in
      *.zip) unzip -p "$archive" "$member" ;;
      *) tar -xzOf "$archive" "$member" 2>/dev/null || tar -xzOf "$archive" "./$member" ;;
    esac >"$1/$name/$out"
    [ -s "$1/$name/$out" ]
    chmod 755 "$1/$name/$out"
  done
