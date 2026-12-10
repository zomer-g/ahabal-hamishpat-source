"""
Builds the test fixture corpus from the recorded responses in the net-hamishpat-api
research repo.

Two things this script exists to do:

1. **Curate.** `Net API/data/samples/` is a probe log, not a fixture set. Most files in
   it are failures, and some files are misleadingly named (a `DecisionSI.GetProcessList` recording is a 5533
   error, not a success). Only the files listed in the scrub map are real, and each is
   renamed to say what it actually is.

2. **Scrub.** The recorded responses carry a real case, real document IDs, and the real
   names of the registrar and judge who signed the decisions. None of that may enter
   this repo, private or not. Every identifier is mapped to the generic placeholder the
   public API docs already use, and personal names are replaced with role labels.

   The document fixture additionally has its base64 payload replaced with a synthetic
   PDF: the original is a genuine court document. The XMLDSig envelope around it is
   preserved byte-for-byte in structure, because that envelope is both the parser's
   target and the template M6 has to reproduce when signing requests.

The map itself — recorded file names and the real values to replace — names a real case,
real document IDs and real people, so it is not in the repo. It lives next to this script
in `scrub-map.local.json` (git-ignored), shaped as:

    {"sources": {"<recorded file>": "<fixture name>", ...},
     "replacements": [["<real value>", "<placeholder>"], ...]}

Run:  python tests/fixtures/scrub.py
"""

from __future__ import annotations

import io
import os
import re
import base64
import json

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.join(HERE, "..", "..", "..", "Net API", "data", "samples")

# The scrub map: recorded file -> fixture name, and real value -> placeholder. Kept out of
# the repo (see the module docstring); the fixture names it produces are listed here so a
# reader can see what the corpus is without it.
MAP_PATH = os.path.join(HERE, "scrub-map.local.json")
FIXTURES = [
    "GetDecisionList.ok.xml",
    "GetProcessList.ok.xml",
    "GetProtocolList.nodata_1868.xml",
    "GetProcessList.badroot_5533.xml",
    "GetSystemTable.rejected_2627.xml",
    "GetSittings.rejected_2627.xml",
    "GetDocument.ok.xml",
]


def load_map() -> tuple[dict[str, str], list[tuple[str, str]]]:
    if not os.path.exists(MAP_PATH):
        raise SystemExit(f"missing scrub map (not in the repo by design): {MAP_PATH}")
    data = json.load(io.open(MAP_PATH, encoding="utf-8"))
    return dict(data["sources"]), [tuple(pair) for pair in data["replacements"]]


# A minimal but genuinely valid PDF, so a test that asserts the %PDF- magic bytes and
# opens the result is testing something real.
SYNTHETIC_PDF = (
    b"%PDF-1.4\n"
    b"1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n"
    b"2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n"
    b"3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]>>endobj\n"
    b"trailer<</Root 1 0 R>>\n"
    b"%%EOF\n"
)


def scrub_identifiers(text: str, replacements: list[tuple[str, str]]) -> str:
    for old, new in replacements:
        text = text.replace(old, new)
    return text


def replace_document_content(text: str) -> str:
    """Swap the real court document for a synthetic PDF, leaving the envelope intact."""
    payload = base64.b64encode(SYNTHETIC_PDF).decode("ascii")
    return re.sub(
        r"(<DocumentContent[^>]*>)[^<]*(</DocumentContent>)",
        lambda m: m.group(1) + payload + m.group(2),
        text,
    )


def main() -> None:
    sources, replacements = load_map()
    written = 0
    for source, target in sources.items():
        path = os.path.join(SRC, source)
        if not os.path.exists(path):
            raise SystemExit(f"missing recorded response: {path}")

        text = io.open(path, encoding="utf-8-sig").read()
        text = scrub_identifiers(text, replacements)
        if "DocumentContent" in text:
            text = replace_document_content(text)

        out = os.path.join(HERE, target)
        io.open(out, "w", encoding="utf-8", newline="").write(text)
        written += 1
        print(f"  {target:38s} {os.path.getsize(out):>8,} bytes   <- {source}")

    # A guard, not a formality: if a scrub target ever survives into the output, the
    # corpus is unsafe to commit and the build should stop.
    leaked = []
    for name in sources.values():
        body = io.open(os.path.join(HERE, name), encoding="utf-8").read()
        for old, _ in replacements:
            if old in body:
                leaked.append((name, old))
    if leaked:
        raise SystemExit(f"scrub failed, unscrubbed values remain: {leaked}")

    print(f"\n{written} fixtures written and verified clean.")


if __name__ == "__main__":
    main()
