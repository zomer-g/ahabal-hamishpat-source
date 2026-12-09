"""Read-only access to the cases אהבל המשפט keeps on this computer.

Reads only the plain index each case folder carries (case.json, written by the app beside
תיק.md). Never writes, never reaches the network, never touches the encrypted files.

    python ahabal_case.py cases
    python ahabal_case.py show 56001-12-22
    python ahabal_case.py entries 56001-12-22 --kind decision --since 2026-01-01
    python ahabal_case.py entries 56001-12-22 --text "פסק דין" --local
    python ahabal_case.py hearings 56001-12-22
"""

import argparse
import json
import os
import re
import sys
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")
sys.stderr.reconfigure(encoding="utf-8")


def data_root() -> Path:
    """Where the app keeps its data: AHABAL_DATA_ROOT, else location.txt, else the default."""
    explicit = os.environ.get("AHABAL_DATA_ROOT")
    if explicit:
        return Path(explicit)

    default = Path(os.environ.get("LOCALAPPDATA", Path.home() / "AppData" / "Local")) / "Ahabal"
    pointer = default / "location.txt"
    if pointer.is_file():
        chosen = pointer.read_text(encoding="utf-8-sig").strip()
        if chosen:
            return Path(chosen)
    return default


def archive() -> Path:
    return data_root() / "archive"


def folder_key(case_number: str) -> str:
    """'56001-12-22', '56001/12/2022' and '56001-12-2022' all name the folder 56001-12-2022."""
    m = re.fullmatch(r"\s*(\d{1,6})\s*[-/]\s*(\d{1,2})\s*[-/]\s*(\d{2}|\d{4})\s*", case_number)
    if not m:
        sys.exit(f"מספר תיק לא מזוהה: {case_number!r}. הצורה: 56001-12-22")
    number, month, year = m.groups()
    if len(year) == 2:
        year = "20" + year
    return f"{int(number)}-{int(month):02d}-{year}"


def load(case_number: str) -> tuple[Path, dict]:
    folder = archive() / folder_key(case_number)
    index = folder / "case.json"
    if not folder.is_dir():
        sys.exit(f"אין תיקייה לתיק {case_number} ב-{archive()}. ייתכן שאינו במעקב, או שאין לו מסמכים במחשב.")
    if not index.is_file():
        sys.exit(f"לתיק {case_number} אין עדיין case.json. הוא נכתב בפתיחת התוכנה ואחרי כל סנכרון.")
    return folder, json.loads(index.read_text(encoding="utf-8"))


def cmd_cases(_args) -> None:
    root = archive()
    if not root.is_dir():
        sys.exit(f"לא נמצאה תיקיית ארכיון ב-{root}.")
    for folder in sorted(root.iterdir()):
        index = folder / "case.json"
        if not index.is_file():
            print(f"{folder.name}\t(אין case.json)")
            continue
        c = json.loads(index.read_text(encoding="utf-8"))
        entries = c.get("entries", [])
        local = sum(1 for e in entries if (e.get("document") or {}).get("path"))
        name = c.get("caseName") or c.get("nickname") or ""
        print(f"{c['caseNumber']}\t{name}\t{c.get('court') or ''}\t{len(entries)} פריטים, {local} במחשב\tנכתב {c.get('generatedAt', '')[:16]}")


def cmd_show(args) -> None:
    folder, c = load(args.case)
    print(f"תיקייה: {folder}")
    print(f"לקריאה: {folder / 'תיק.md'}")
    for key in ("caseNumber", "caseName", "nickname", "court", "status", "subject", "identity", "generatedAt"):
        if c.get(key):
            print(f"{key}: {c[key]}")
    for source in (c.get("api") or {}, c.get("portal") or {}):
        state = "נאסף " + (source.get("updatedAt") or "")[:16] if source.get("collected") else "לא נאסף"
        print(f"{source.get('name')}: {state} {source.get('problem') or ''}".rstrip())
    kinds = {}
    for e in c.get("entries", []):
        kinds[e["kindLabel"]] = kinds.get(e["kindLabel"], 0) + 1
    print("פריטים: " + ", ".join(f"{k} {n}" for k, n in sorted(kinds.items(), key=lambda kv: -kv[1])))


def cmd_entries(args) -> None:
    folder, c = load(args.case)
    shown = 0
    for e in c.get("entries", []):
        date = e.get("date")
        if args.kind and e["kind"] != args.kind and e["kindLabel"] != args.kind:
            continue
        if args.since and (date is None or date < args.since):
            continue
        if args.until and (date is None or date > args.until):
            continue
        if args.source and args.source not in e["source"]:
            continue
        haystack = " ".join([e["title"], e.get("by") or "", json.dumps(e.get("asShown") or {}, ensure_ascii=False)])
        if args.text and args.text not in haystack:
            continue
        doc = e.get("document") or {}
        if args.local and not doc.get("path"):
            continue

        if doc.get("path"):
            where = str(folder / doc["path"]) + ("" if doc.get("textLayer") else "  [תמונות עמוד, ללא טקסט]")
        elif doc:
            where = "לא במחשב" + (f" — {doc['problem']}" if doc.get("problem") else "")
        else:
            where = "אין מסמך"
        print(f"{date or 'תאריך לא ידוע'}\t{e['kindLabel']}\t{e['title']}\t{e['source']}\t{where}")
        for a in e.get("attachments", []):
            target = str(folder / a["path"]) if a.get("path") else "לא במחשב"
            print(f"\t└ {a.get('name')}\t{target}")
        shown += 1
    print(f"— {shown} פריטים", file=sys.stderr)


def cmd_hearings(args) -> None:
    _, c = load(args.case)
    for h in c.get("hearings", []):
        print("\t".join(str(h.get(k) or "") for k in ("date", "start", "end", "type", "status", "judges")))


def main() -> None:
    parser = argparse.ArgumentParser(description="קריאה בלבד בתיקים שאהבל המשפט שומר במחשב")
    sub = parser.add_subparsers(dest="command", required=True)

    sub.add_parser("cases").set_defaults(run=cmd_cases)

    show = sub.add_parser("show")
    show.add_argument("case")
    show.set_defaults(run=cmd_show)

    entries = sub.add_parser("entries")
    entries.add_argument("case")
    entries.add_argument("--kind", help="decision · verdict · motion · plea · protocol · process, או השם בעברית")
    entries.add_argument("--since", help="YYYY-MM-DD")
    entries.add_argument("--until", help="YYYY-MM-DD")
    entries.add_argument("--source", help="'ממשק' או 'אתר'")
    entries.add_argument("--text", help="מחרוזת בכותרת, בחותם או בשורה כפי שהוצגה")
    entries.add_argument("--local", action="store_true", help="רק מה שקובץ שלו במחשב")
    entries.set_defaults(run=cmd_entries)

    hearings = sub.add_parser("hearings")
    hearings.add_argument("case")
    hearings.set_defaults(run=cmd_hearings)

    args = parser.parse_args()
    args.run(args)


if __name__ == "__main__":
    main()
