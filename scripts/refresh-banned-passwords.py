#!/usr/bin/env python3
"""Rebuild the bundled banned password list (roadmap 1.5 PR 6a, D13; CJIS IA-5(1)(a)(1), (10) to (13)).

The quarterly refresh in the runbook (.claude/skills/production-operations/references/runbook.md, "Refresh the banned
password list") downloads the two source lists from SecLists into an empty directory of its own and runs:

    python3 -I scripts/refresh-banned-passwords.py --commit <SecLists commit> --date <YYYY-MM-DD> NCSC_FILE XATO_FILE

It writes Shared.Infrastructure/Identity/BannedPasswords/passwords.txt.gz (each entry NFKC-normalised, without format
characters, lower-cased and trimmed, as BannedPasswordList compares a password; empty entries and entries holding any
other control, surrogate, private-use or unassigned character dropped;
duplicates removed; sorted; gzip with no timestamp, so the same input gives the same bytes) and rewrites the Version,
Entries and Source lines of version.txt. ConfigurationKeys.BannedPasswordListVersion is then set to the new date by hand;
BannedPasswordListTests fails until it is.
"""
import argparse
import gzip
import re
import sys
import unicodedata
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
TARGET = ROOT / "Shared.Infrastructure" / "Identity" / "BannedPasswords"
MINIMUM_ENTRIES = 100_000


def lower(character: str) -> str:
    """One character in lower case as .NET's ToLowerInvariant gives it: its single-character mapping, or the character
    itself where Unicode's mapping is longer (U+0130, which .NET leaves as it is). str.lower() on a whole string would
    apply the full and context-sensitive mappings instead (the final sigma, U+0130 as two characters).
    BannedPasswordListTests checks that every entry is already in the form BannedPasswordList.Normalise compares."""
    lowered = character.lower()
    return lowered if len(lowered) == 1 else character


def normalise(text: str) -> str:
    """As BannedPasswordList.Normalise compares a password: NFKC, no format characters, lower case, trimmed."""
    composed = unicodedata.normalize("NFKC", text)
    visible = "".join(c for c in composed if unicodedata.category(c) != "Cf")
    return "".join(lower(c) for c in visible).strip()


def entries(paths):
    seen = set()
    for path in paths:
        with open(path, encoding="utf-8", errors="strict") as source:
            for line in source:
                entry = normalise(line.rstrip("\r\n"))
                if entry and not any(unicodedata.category(c).startswith("C") for c in entry):
                    seen.add(entry)
    return sorted(seen)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--commit", required=True, help="the SecLists commit the files were downloaded from")
    parser.add_argument("--date", required=True, help="the download date, YYYY-MM-DD: the list's version")
    parser.add_argument("ncsc", help="Passwords/Common-Credentials/100k-most-used-passwords-NCSC.txt")
    parser.add_argument("xato", help="Passwords/Common-Credentials/xato-net-10-million-passwords-100000.txt")
    args = parser.parse_args()

    if not re.fullmatch(r"\d{4}-\d{2}-\d{2}", args.date):
        parser.error("--date must be YYYY-MM-DD")
    if not re.fullmatch(r"[0-9a-f]{40}", args.commit):
        parser.error("--commit must be a full 40-character commit id")

    listed = entries([args.ncsc, args.xato])
    if len(listed) < MINIMUM_ENTRIES:
        print(f"Only {len(listed)} entries; the specification asks for at least {MINIMUM_ENTRIES}.", file=sys.stderr)
        return 1

    data = ("\n".join(listed) + "\n").encode("utf-8")
    with open(TARGET / "passwords.txt.gz", "wb") as out:
        with gzip.GzipFile(filename="", mode="wb", fileobj=out, compresslevel=9, mtime=0) as packed:
            packed.write(data)

    version = TARGET / "version.txt"
    text = version.read_text(encoding="utf-8")
    for pattern, replacement in [
        (r"(?m)^Version: .*$", f"Version: {args.date}"),
        (r"(?m)^Entries: .*$", f"Entries: {len(listed)}"),
        (r"(?m)^(Source: SecLists \([^)]*\)), commit [0-9a-fA-F]+, downloaded [0-9-]+:$",
         rf"\1, commit {args.commit}, downloaded {args.date}:"),
    ]:
        text, replaced = re.subn(pattern, replacement, text)
        if replaced != 1:
            # Nothing written yet but the list: a version.txt whose lines no longer match would keep a stale date or commit.
            print(f"version.txt has {replaced} lines matching {pattern!r}, not one: update it by hand.", file=sys.stderr)
            return 1
    version.write_text(text, encoding="utf-8")
    print(f"{len(listed)} entries, version {args.date}. Now set ConfigurationKeys.BannedPasswordListVersion to \"{args.date}\".")
    return 0


if __name__ == "__main__":
    sys.exit(main())
