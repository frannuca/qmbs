#!/usr/bin/env bash
# Builds and tests everything: native kernel (CMake + ctest), installs it to artifacts/native,
# then builds the .NET solution and runs the test suite with the native kernel required.
#
#   scripts/build.sh            # Release
#   CONFIG=Debug scripts/build.sh
#   SKIP_TESTS=1 scripts/build.sh
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CONFIG="${CONFIG:-Release}"
cd "$ROOT"

# macOS: if Xcode is installed but its license has not been accepted, the /usr/bin compiler shims refuse to run.
# Fall back to the standalone Command Line Tools when they are present.
if [[ "$(uname)" == "Darwin" && -z "${DEVELOPER_DIR:-}" ]] && ! xcrun clang --version >/dev/null 2>&1; then
  if [[ -d /Library/Developer/CommandLineTools ]]; then
    echo "note: using /Library/Developer/CommandLineTools (accept the Xcode license with 'sudo xcodebuild -license' to use Xcode)"
    export DEVELOPER_DIR=/Library/Developer/CommandLineTools
  fi
fi

echo "==> native kernel ($CONFIG)"
cmake -S native -B native/build -DCMAKE_BUILD_TYPE="$CONFIG"
cmake --build native/build --config "$CONFIG" --parallel
if [[ -z "${SKIP_TESTS:-}" ]]; then
  ctest --test-dir native/build -C "$CONFIG" --output-on-failure
fi
cmake --install native/build --config "$CONFIG"

echo "==> .NET solution ($CONFIG)"
dotnet build Qmbs.slnx -c "$CONFIG" -nologo
if [[ -z "${SKIP_TESTS:-}" ]]; then
  QMBS_REQUIRE_NATIVE=1 dotnet test Qmbs.slnx -c "$CONFIG" --no-build -nologo
fi

echo "==> done. Try: dotnet src/Qmbs.Cli/bin/$CONFIG/net10.0/qmbs.dll price examples/umbs30_hullwhite.json"
