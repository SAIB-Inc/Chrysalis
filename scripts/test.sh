#!/usr/bin/env bash
# The offline tests of a Release build (build first), every test project, with the integration tests
# that need no node (trait Needs=Nothing). Results go to a new folder under out/, which is printed.
# Arguments go to dotnet test. The exit code is dotnet test's.
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.."
mkdir -p out
results=$(mktemp -d out/test-results.XXXXXX)
echo "results: $results"
exec dotnet test -c Release --no-build --no-restore --results-directory "$results" --results-directory-layout per-module "$@" \
  -- --filter 'Category!=Integration|Needs=Nothing' --report-xunit-trx --report-xunit-trx-filename tests.trx
