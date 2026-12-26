"""Build docs/MBS_Theory.pdf: the introduction (mbs_theory.tex, which inputs calibration.tex and reads curve.dat)
followed by the quantitative modelling notes (model_notes.tex).

    cd docs/latex
    pdflatex -output-directory build mbs_theory.tex     # run three times for references and the table of contents
    python assemble_theory.py
"""
from pathlib import Path
import subprocess
import os

from pypdf import PdfReader, PdfWriter

here = Path(__file__).resolve().parent
intro = PdfReader(here / "build/mbs_theory.pdf")
# Continue the printed numbers even when the length of the introduction changes.
subprocess.run(
    ["pdflatex" if os.getenv("QMBS_PDFLATEX") == "1" else "lualatex", "-halt-on-error", "-interaction=nonstopmode", "-output-directory=build",
     "-jobname=model_notes", rf"\def\firstnotepage{{{len(intro.pages) + 1}}}\input{{model_notes.tex}}"],
    cwd=here, check=True,
)
notes = PdfReader(here / "build/model_notes.pdf")
titles = ["First cash flow", "Curve and volatility", "Refinancing",
          "Price, spread and risk", "ATM volatility surface"]
if len(notes.pages) != len(titles):
    raise ValueError("Update the supplement bookmarks for the new pagination of model_notes.pdf")

writer = PdfWriter(clone_from=intro)  # keeps the introduction's own bookmarks
start = len(writer.pages)
writer.append(notes, import_outline=False)
parent = writer.add_outline_item("Quantitative modelling notes", start)
for index, title in enumerate(titles, start):
    writer.add_outline_item(title, index, parent=parent)
# Operational appendix follows the quantitative notes.
subprocess.run(
    ["pdflatex", "-halt-on-error", "-interaction=nonstopmode", "-output-directory=build",
     "-jobname=pipeline_appendix", rf"\def\firstpipelinepage{{{len(writer.pages) + 1}}}\input{{pipeline_appendix.tex}}"],
    cwd=here, check=True,
)
appendix = PdfReader(here / "build/pipeline_appendix.pdf")
appendix_start = len(writer.pages)
writer.append(appendix, import_outline=False)
writer.add_outline_item("Operational pipeline: versioned pricing inputs", appendix_start)
out = here / "build/MBS_Theory.pdf"
writer.write(out)
if len(PdfReader(out).pages) != start + len(titles) + len(appendix.pages):
    raise ValueError("Incomplete PDF")
out.replace(here.parent / out.name)

