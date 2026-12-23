#!/usr/bin/env bash
# Runs the integration tests; extra arguments go to dotnet test. Endpoints and credentials come from the environment only.
#   run.sh           every Category=Integration test
#   run.sh --funded  the funded tests, with the funded opt-in set for this run only
#   run.sh --devnet  the tests a devnet can serve; test/devnet/devnet.sh starts it. CHRYSALIS_DEVNET_PART=<fragment> narrows them.
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.."
unset CHRYSALIS_IT_FUNDED
filter='Category=Integration'
case "${1:-}" in
  --funded)
    export CHRYSALIS_IT_FUNDED=1
    filter='Category=Integration&FullyQualifiedName~FundedIntegrationTests'
    shift ;;
  --devnet)
    magic=$(sed -n 's/.*"networkMagic": *\([0-9][0-9]*\).*/\1/p' test/devnet/shelley-spec.json)
    [[ -n $magic && ${CHRYSALIS_NETWORK_MAGIC:-} == "$magic" ]] || { printf '%s\n' "run.sh --devnet: CHRYSALIS_NETWORK_MAGIC is not the devnet's" >&2; exit 2; }
    part=${CHRYSALIS_DEVNET_PART:-}
    [[ $part =~ ^[A-Za-z0-9_.]{0,128}$ ]] || { printf '%s\n' 'run.sh --devnet: CHRYSALIS_DEVNET_PART must be a test-name fragment' >&2; exit 2; }
    export CHRYSALIS_IT_FUNDED=1
    filter="$filter&FullyQualifiedName!~DijkstraIntegrationTests&FullyQualifiedName!~BlockfrostPreprodParametersMatchCli"
    [[ -z $part ]] || filter="$filter&FullyQualifiedName~$part"
    shift ;;
esac
exec dotnet test --project src/Chrysalis.IntegrationTests/Chrysalis.IntegrationTests.csproj "$@" -- --filter "$filter"
