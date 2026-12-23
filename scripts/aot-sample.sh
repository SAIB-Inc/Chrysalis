#!/usr/bin/env bash
# Publishes samples/AotSample as a NativeAOT binary for this machine, warnings as errors, into out/aot-sample and runs it.
# Needs the native toolchain that NativeAOT publishing requires on the platform. The exit code is the sample's, or dotnet's when the publish fails.
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.."
dotnet publish samples/AotSample -warnaserror -o out/aot-sample
exec out/aot-sample/AotSample
