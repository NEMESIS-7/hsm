"""
One-time helper: pull the text out of the hymnal PDF into data/hymnal-pages.json.

    python tools/HymnalImport/extract_hymnal.py "C:/Users/<you>/Downloads/HYMNAL UPDATED.pdf"

The PDF letter-spaces its capitals ("T H E  L O R D" – one space between letters, two between words),
so this joins the letters back into words. Everything else (finding titles, removing the doubled
copies, splitting into sections and slides) happens in HsmProjector.Core.Songs.HymnalParser, which has tests.
Needs:  pip install pypdf
"""
import json, re, sys
from pathlib import Path
import pypdf

def despace(line: str) -> str:
    words = re.split(r"\s{2,}", line.strip())
    return " ".join(w.replace(" ", "") for w in words if w)

def main(pdf_path: str) -> None:
    reader = pypdf.PdfReader(pdf_path)
    pages = []
    for number, page in enumerate(reader.pages, start=1):
        lines = [despace(l) for l in (page.extract_text() or "").split("\n")]
        pages.append({"page": number, "lines": [l for l in lines if l]})
    out = Path(__file__).resolve().parents[2] / "data" / "hymnal-pages.json"
    out.write_text(json.dumps(pages, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"wrote {out} ({len(pages)} pages)")

if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    main(sys.argv[1])
