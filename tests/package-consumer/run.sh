#!/usr/bin/env bash
# The package consumer of #1480: builds tests/package-consumer against the packages in artifacts/packages only and renders
# a page in-process and out-of-process. Pack first: dotnet pack -c Release -o artifacts/packages [--version-suffix <s>].
# Usage: tests/package-consumer/run.sh [version]   (default 0.1.0; with a suffix e.g. 0.1.0-ci.1)
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
version="${1:-0.1.0}"
rm -rf "$here/bin" "$here/obj"
dotnet build "$here/PackageConsumer.csproj" -c Release -p:ManagedWebEngineVersion="$version"
out="$here/bin/Release/net11.0"
for program in ManagedWebEngine.Renderer ManagedWebEngine.Network ManagedWebEngine.GpuProcess ManagedWebEngine.Sandbox.Linux.Launcher; do
  test -f "$out/$program.dll" || { echo "missing next to the output: $program.dll" >&2; exit 1; }
done
dotnet "$out/PackageConsumer.dll"
