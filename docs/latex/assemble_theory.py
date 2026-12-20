"""Append the current modelling notes to the original, PDF-only introduction."""
from io import BytesIO
from pathlib import Path
from subprocess import check_output

from pypdf import PdfReader, PdfWriter

here = Path(__file__).resolve().parent
original = "fd3551dc14885fa2cf078b9748061ba4dc36de13:docs/MBS_Theory.pdf"
base = PdfReader(BytesIO(check_output(["git", "show", original], cwd=here)))
if len(base.pages) != 21:
    raise ValueError("Check the pagination of the original introduction")
writer = PdfWriter(clone_from=base)
writer.append(here / "build/model_notes.pdf", import_outline=False)
titles = ["First cash flow", "Curve and volatility", "Refinancing",
          "Price, spread and risk", "ATM volatility surface"]
if len(writer.pages) != 21 + len(titles):
    raise ValueError("Update the supplement bookmarks for the new pagination")
parent = writer.add_outline_item("Quantitative modelling notes", 21)
for index, title in enumerate(titles, 21):
    writer.add_outline_item(title, index, parent=parent)
out = here / "build/MBS_Theory.pdf"
writer.write(out)
if len(PdfReader(out).pages) != 26:
    raise ValueError("Incomplete PDF")
out.replace(here.parent / out.name)
