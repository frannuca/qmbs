"""Build docs/MBS_Theory.pdf: the introduction (mbs_theory.tex, which inputs calibration.tex and reads curve.dat)
followed by the quantitative modelling notes (model_notes.tex).

    cd docs/latex
    pdflatex -output-directory build mbs_theory.tex     # run three times for references and the table of contents
    lualatex -output-directory build model_notes.tex
    python assemble_theory.py
"""
from pathlib import Path

from pypdf import PdfReader, PdfWriter

here = Path(__file__).resolve().parent
intro = PdfReader(here / "build/mbs_theory.pdf")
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
out = here / "build/MBS_Theory.pdf"
writer.write(out)
if len(PdfReader(out).pages) != start + len(titles):
    raise ValueError("Incomplete PDF")
out.replace(here.parent / out.name)
