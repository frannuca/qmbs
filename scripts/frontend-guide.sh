#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../docs/latex"
latexmk -pdf -interaction=nonstopmode -halt-on-error -outdir=build frontend_guide.tex
cp build/frontend_guide.pdf ../QMBS_Frontend_Guide.pdf
