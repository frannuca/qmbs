#!/usr/bin/env bash
# Runs the Blazor desk front end on http://localhost:5285 (or PORT).
#
#   scripts/web.sh                    # examples/ and data/qmbs.db (or $QMBS_DB)
#   QMBS_DB=/path/to.db scripts/web.sh
#   PORT=8080 scripts/web.sh
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
exec dotnet run --project src/Qmbs.Web -c Release --urls "http://localhost:${PORT:-5285}"
