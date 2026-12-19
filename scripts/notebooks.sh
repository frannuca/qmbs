#!/usr/bin/env bash
# Sets up the notebook environment (.venv) and either launches JupyterLab or re-executes every notebook.
#
#   scripts/notebooks.sh            # launch JupyterLab in notebooks/
#   scripts/notebooks.sh --execute  # run all notebooks headless and save outputs (used to refresh results)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
if [[ ! -x .venv/bin/python ]]; then
  python3 -m venv .venv
fi
.venv/bin/pip install -q -r notebooks/requirements.txt
dotnet build src/Qmbs.Cli -c Release -nologo -v q

if [[ "${1:-}" == "--execute" ]]; then
  for nb in notebooks/0*.ipynb; do
    .venv/bin/jupyter nbconvert --to notebook --execute --inplace --ExecutePreprocessor.timeout=1800 "$nb"
  done
else
  exec .venv/bin/jupyter lab --notebook-dir=notebooks
fi
