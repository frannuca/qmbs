#!/usr/bin/env bash
# Builds the .NET solution and runs the test suite.
#
#   scripts/build.sh            # Release
#   CONFIG=Debug scripts/build.sh
#   SKIP_TESTS=1 scripts/build.sh
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CONFIG="${CONFIG:-Release}"
cd "$ROOT"

echo "==> .NET solution ($CONFIG)"
dotnet build Qmbs.slnx -c "$CONFIG" -nologo
if [[ -z "${SKIP_TESTS:-}" ]]; then
  dotnet test Qmbs.slnx -c "$CONFIG" --no-build -nologo
fi

echo "==> done. Try: dotnet src/Qmbs.Cli/bin/$CONFIG/net10.0/qmbs.dll price examples/umbs30_hullwhite.json"
