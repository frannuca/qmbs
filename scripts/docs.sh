#!/usr/bin/env bash
# Builds the LaTeX code guide (docs/latex/qmbs_code_guide.tex) with LuaLaTeX and copies the PDF to docs/.
# Code excerpts are read from the source tree at build time, so rebuild after code changes.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT/docs/latex"
if [[ "${QMBS_PDFLATEX:-}" == 1 ]]; then
    python prepare_code_guide_pdftex.py
    latexmk -pdf -interaction=nonstopmode -halt-on-error -outdir=build -jobname=qmbs_code_guide build/qmbs_code_guide_pdftex.tex
else
    latexmk -lualatex -interaction=nonstopmode -halt-on-error -outdir=build qmbs_code_guide.tex
    rm -f qmbs_code_guide-excerpt.tmp
fi
cp build/qmbs_code_guide.pdf "$ROOT/docs/qmbs_code_guide.pdf"
echo "wrote docs/qmbs_code_guide.pdf"
