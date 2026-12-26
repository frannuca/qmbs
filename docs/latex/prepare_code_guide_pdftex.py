"""Portable pdfLaTeX fallback for the guide when LuaLaTeX/fontspec is unavailable.

Extract the same checked source ranges into build/ and transliterate Unicode
inside code listings to ASCII for pdfTeX's listings package. Ordinary prose
and mathematical notation otherwise retain the LaTeX source.
"""
from pathlib import Path
import re
import unicodedata

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
BUILD = HERE / "build"
BUILD.mkdir(exist_ok=True)
src = (HERE / "qmbs_code_guide.tex").read_text()
src = src.replace(
    "\\usepackage{fontspec}\n\\usepackage{unicode-math}\n"
    "\\setmainfont{TeX Gyre Pagella}\n\\setmathfont{TeX Gyre Pagella Math}\n"
    "\\setmonofont{DejaVu Sans Mono}[Scale=0.82]",
    "\\usepackage[T1]{fontenc}\n\\usepackage{mathpazo}\n"
    "\\renewcommand{\\ttdefault}{lmtt}\n\\renewcommand{\\sfdefault}{lmss}\n"
    "\\DeclareUnicodeCharacter{0394}{\\ensuremath{\\Delta}}",
)
src = src.replace(r"\usepackage{microtype}", r"\usepackage[expansion=false]{microtype}")
start = src.index("\\directlua{")
end = src.index("\\newtcolorbox", start)
src = src[:start] + r"""
\newcommand{\fallbackexcerpt}[6]{%
  \lstinputlisting[language={#1},firstnumber=#3,
    title={\small\texttt{\detokenize{#2}}\,:\,#3--#4\quad\textrm{#6}}]{#5}}
""" + src[end:]
trans = str.maketrans({"−": "-", "–": "-", "—": "-", "→": "->", "≤": "<=", "≥": ">=",
                       "·": "*", "×": "*", "÷": "/", "Δ": "delta", "κ": "kappa", "σ": "sigma",
                       "ρ": "rho", "α": "alpha", "β": "beta", "η": "eta", "θ": "theta", "π": "pi",
                       "√": "sqrt", "Σ": "sum", "∞": "infinity", "±": "+/-", "²": "^2", "₀": "0",
                       "₁": "1", "ᵢ": "i", "…": "...", "≠": "!=", "≈": "~", "∈": "in",
                       "∑": "sum", "‖": "||", "μ": "mu", "ε": "epsilon", "φ": "phi", "λ": "lambda"})
def ascii_listing(s):
    return unicodedata.normalize("NFKD", s.translate(trans)).encode("ascii", "replace").decode()

counter = 0
def excerpt(m):
    global counter
    language, name, first, last = m.groups()
    lines = (ROOT / name).read_text().splitlines()
    lo, hi = int(first), int(last)
    if not 1 <= lo <= hi <= len(lines):
        raise ValueError(f"Invalid excerpt {name}:{first}-{last} of {len(lines)} lines")
    counter += 1
    file = BUILD / f"guide-excerpt-{counter}.txt"
    file.write_text(ascii_listing("\n".join(lines[lo-1:hi])) + "\n")
    return rf"\fallbackexcerpt{{{language}}}{{{name}}}{{{first}}}{{{last}}}{{build/{file.name}}}"

src = re.sub(r"\\excerpt\{([^{}]+)\}\{([^{}]+)\}\{(\d+)\}\{(\d+)\}", excerpt, src)
src = re.sub(r"(\\begin\{lstlisting\}[^\n]*\n)(.*?)(\\end\{lstlisting\})",
             lambda m: m[1] + ascii_listing(m[2]) + m[3], src, flags=re.S)
(BUILD / "qmbs_code_guide_pdftex.tex").write_text(src)
