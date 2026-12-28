#!/usr/bin/env python3
"""Checks the CJIS control matrix, Documents/cjis-evidence/controls.yml (roadmap 1.6, D34 and D35).

Run from anywhere: python3 scripts/check-cjis-evidence.py [--root DIR]

The control ids are the first cells of the tables headed "| Control | Requirement in brief |" in the digest
(.claude/skills/ncic-cjis/references/cjis-security-policy.md). It fails when:
  * a digest id is missing from the matrix, is there twice, or the matrix has one the digest does not have;
  * a field is unknown, missing, or holds a value outside its list;
  * a status claims more than its hands and its evidence allow (`check_status` holds the rules);
  * an evidence pointer does not resolve: the test exists and is not skipped, the file holds the member, the
    document has the heading, the owner's checklist has the line;
  * a `closed_by` item does not exist, or is a pull request its specification has already ticked, or a row of the
    classic retirement plan struck through as built: the pull request that closes a row updates the
    row. (A ticked line of the owner's checklist stays: it says whose part the rest is.)
  * a VERIFY note of the digest that names a control is on none of the rows it names.

What the fields mean is in Documents/cjis-evidence/README.md. The file is YAML, read here without a dependency, so
only a part of YAML is accepted (`parse_matrix`), and what is accepted reads the same in any YAML reader.

Exits 1 and prints one line per problem; plain Python 3, no dependencies.
"""

from __future__ import annotations

import argparse
import datetime
import functools
import json
import os
import pathlib
import re
import sys
from collections import Counter

ROOT = pathlib.Path(__file__).resolve().parents[1]
MATRIX = "Documents/cjis-evidence/controls.yml"
DIGEST = ".claude/skills/ncic-cjis/references/cjis-security-policy.md"
SPEC = "Documents/specs/1.6-production-readiness.md"
ROADMAP = "Documents/rms-feature-roadmap.md"
CLASSIC = "Documents/classic-retirement-plan.md"
# Roadmap items whose pull requests are listed in another item's specification.
SPEC_OF_ITEM = {"1.20": "3.3"}

SKIP_DIRS = {".git", "node_modules", "bin", "obj", ".vs", "dist", "TestResults"}
# Review sub-agents work in git worktrees under here; their stale copies must not be indexed.
SKIP_PATHS = {".claude/worktrees"}

SOFTWARE = {"application", "hosting"}
HANDS = SOFTWARE | {"provider", "vendor", "agency", "csa"}
STATUSES = {"met", "partly", "not-met", "duty", "not-applicable"}
CLOUD = {"provider", "both", "agency", "cso"}
KINDS = {"test", "code", "infra", "doc", "record", "owner"}
FIELDS = {"id", "title", "cloud", "hands", "status", "stops_at", "closed_by", "evidence", "verify"}
REQUIRED = ("id", "title", "cloud", "hands", "status")
LISTS = {"hands", "closed_by"}

KEY = re.compile(r"^([a-z_]+):(?: (.*))?$")
# Plain text another YAML reader would take for a number, a date, a boolean or nothing: it must be quoted.
NOT_TEXT = re.compile(
    r"^(?:[-+.\d][\d_.,:eExXa-fA-F+-]*|[-+]?\.(?:inf|nan)|\d{4}-\d\d?-\d\d?(?:t|\s+)\d.*"
    r"|true|false|yes|no|on|off|null|~|y|n|=|<<)$",
    re.IGNORECASE,
)
CONTROL_TABLE = "| Control | Requirement in brief |"
VERIFY_NOTE = re.compile(r"<!-- VERIFY: (.*?)-->", re.DOTALL)
OWNER_LINE = re.compile(r"^- \[[ xX]\] \*\*(O\d+)\.")
PR_LINE = re.compile(r"^- \[([ xX])\] \*\*PR (\d+[a-z]?)\b")
PR_TOKEN = re.compile(r"^(\S+) PR (\d+)([a-z]?)$")
TEST_NAME = re.compile(r"^([A-Za-z_]\w*)\.([A-Za-z_]\w*)$")
WEB_TEST = re.compile(r"^(web/\S+\.test\.tsx?)#(.+)$")
WEB_SKIPPED_GROUP = re.compile(r"^\s*describe\.(?:skip|skipIf|runIf|todo)\b")
CONTROL_ID = re.compile(r"^(?:[A-Z]{2}-\d|\d+\.\d)")
CLASS_LINE = re.compile(r"^(\s*)(?:[a-z]+\s+)*(?:class|record)\s+(\w+)")
TEST_ATTRIBUTE = re.compile(r"\[(?:\w+, )*\w*(?:Fact|Theory)\b")
COMMENT = re.compile(r"/\*.*?\*/|(?:(?<=\s)|^)(?:#|//)[^\n]*", re.DOTALL | re.MULTILINE)
RECORD = re.compile(r"^(\d{4}-\d{2}-\d{2}), \S")


class Tree:
    """The repository's files, read once."""

    def __init__(self, root: pathlib.Path):
        self.root = root
        self.files: set[str] = set()
        for base, dirs, names in os.walk(root):
            rel_base = pathlib.Path(base).relative_to(root).as_posix()
            prefix = "" if rel_base == "." else f"{rel_base}/"
            # Index only this checkout's own files: skip a nested git worktree or checkout
            # (a directory holding a `.git` file or directory) and the worktrees folder.
            dirs[:] = [
                d for d in dirs
                if d not in SKIP_DIRS
                and f"{prefix}{d}" not in SKIP_PATHS
                and not os.path.lexists(os.path.join(base, d, ".git"))
            ]
            self.files.update(f"{prefix}{n}" for n in names)

    @functools.lru_cache(maxsize=None)
    def text(self, rel: str) -> str:
        return (self.root / rel).read_text(encoding="utf-8", errors="replace")

    @functools.lru_cache(maxsize=None)
    def lines(self, rel: str) -> list[str]:
        return self.text(rel).splitlines()

    @functools.lru_cache(maxsize=None)
    def headings(self, rel: str) -> frozenset[str]:
        out, fenced = set(), False
        for line in self.lines(rel):
            if line.lstrip().startswith("```"):
                fenced = not fenced
            elif not fenced and re.match(r"#{1,6} ", line):
                out.add(line.lstrip("#").strip())
        return frozenset(out)

    @functools.cached_property
    def test_classes(self) -> dict[str, list[str]]:
        """Class name to the files of the test projects (the folders named *Tests) that declare it."""
        out: dict[str, list[str]] = {}
        for rel in sorted(self.files):
            if rel.endswith(".cs") and rel.split("/", 1)[0].endswith("Tests"):
                for line in self.lines(rel):
                    m = CLASS_LINE.match(line)
                    if m:
                        out.setdefault(m.group(2), []).append(rel)
        return out

    @functools.cached_property
    def owner_lines(self) -> set[str]:
        return {m.group(1) for m in map(OWNER_LINE.match, self.lines(SPEC)) if m}

    def spec_of(self, item: str) -> str | None:
        prefix = f"Documents/specs/{SPEC_OF_ITEM.get(item, item)}-"
        found = [f for f in self.files if f.startswith(prefix) and f.endswith(".md")]
        return found[0] if len(found) == 1 else None

    @functools.lru_cache(maxsize=None)
    def pull_requests(self, spec: str) -> dict[str, tuple[bool, str]]:
        """The pull requests of a specification's Progress list, each with whether it is ticked and what it says."""
        out: dict[str, tuple[bool, str]] = {}
        current = None
        for line in self.lines(spec):
            m = PR_LINE.match(line)
            if m:
                current = m.group(2)
                out[current] = (m.group(1) != " ", line)
            elif current and line.startswith(" "):
                out[current] = (out[current][0], f"{out[current][1]}\n{line}")
            elif line.strip():
                current = None
        return out


class Row(dict):
    """One entry of the matrix, with the line it starts on."""

    def __init__(self, line: int):
        super().__init__()
        self.line = line
        self.unread = False  # a line of it was refused, so its rules cannot be judged

    @property
    def name(self) -> str:
        return self.get("id") or "(no id)"


# ----------------------------------------------------------------------------------------------- reading the matrix


def scalar(raw: str) -> str:
    """The value of a one-line scalar: double-quoted, or plain text that no YAML reader takes for something else."""
    if raw.startswith('"'):
        try:
            value = json.loads(raw)
        except ValueError:
            raise ValueError(f"not a double-quoted value: {raw}") from None
        if not value.strip():
            raise ValueError("an empty value")
        return value
    if raw == "" or raw != raw.strip():
        raise ValueError("an empty value or stray spaces")
    if raw[0] in "'[]{}>|*&!%#@`,?-" or re.search(r":\s|\s#|:$|\t", raw) or NOT_TEXT.match(raw):
        raise ValueError(f'put this value in double quotes: {raw}')
    return raw


def inline_list(raw: str) -> list[str]:
    if not (raw.startswith("[") and raw.endswith("]")):
        raise ValueError(f"expected a list such as [a, b]: {raw}")
    parts = [part.strip() for part in raw[1:-1].split(",")]
    if any(re.search(r"[\[\]{}]", part) for part in parts):
        raise ValueError(f"a list holds plain names, without brackets of its own: {raw}")
    return [scalar(part) for part in parts]


def parse_matrix(text: str) -> tuple[list[Row], list[str]]:
    """The entries under `controls:`, and one message per line that is not in the accepted form.

    Accepted: comment lines; `  - id: value` to start an entry and `    key: value` inside it; a value that is plain,
    double-quoted, an inline list, or a `>-` block indented by six; and under `evidence:`, lines `      - kind: value`.
    """
    rows: list[Row] = []
    errors: list[str] = []
    lines = text.splitlines()
    row: Row | None = None
    started = in_evidence = False
    i = 0

    def err(n: int, message: str) -> None:
        errors.append(f"{MATRIX}:{n}: {row.name + ': ' if row is not None else ''}{message}")
        if row is not None:
            row.unread = True

    while i < len(lines):
        line, n = lines[i], i + 1
        i += 1
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        if not started:
            if line != "controls:":
                err(n, "expected `controls:` before the entries")
            started = True
            continue
        if line.startswith("      - ") and in_evidence and row is not None:
            pointer = KEY.match(line[8:])
            try:
                if not pointer:
                    raise ValueError("expected `kind: value`")
                row["evidence"].append((pointer.group(1), scalar(pointer.group(2) or "")))
            except ValueError as e:
                err(n, f"evidence: {e}")
            continue
        in_evidence = False
        if line.startswith("  - "):
            row = Row(n)
            rows.append(row)
        elif not line.startswith("    ") or line[4:5].isspace() or row is None:
            err(n, f"cannot read this line: {line.strip()}")
            continue
        field = KEY.match(line[4:])
        if not field:
            err(n, f"expected `field: value`: {line.strip()}")
            continue
        key, raw = field.group(1), field.group(2) or ""
        if key in row:
            err(n, f"`{key}` is given twice")
        try:
            if key == "evidence":
                if raw:
                    raise ValueError("the pointers go on their own lines")
                row[key] = []
                in_evidence = True
            elif raw == ">-":
                block = []
                while i < len(lines) and re.match(r" {6}\S", lines[i]):
                    if lines[i] != lines[i].rstrip():
                        err(i + 1, f"{key}: a space at the end of the line")
                    block.append(lines[i].strip())
                    i += 1
                if not block:
                    raise ValueError("an empty block")
                after = next((line for line in lines[i:] if line.strip()), "")
                if after.startswith("      "):
                    raise ValueError("a block is lines indented by six, with no blank line inside")
                row[key] = " ".join(block)
            else:
                row[key] = inline_list(raw) if key in LISTS else scalar(raw)
        except ValueError as e:
            err(n, f"{key}: {e}")
    return rows, errors


def digest_ids(tree: Tree) -> list[str]:
    out, in_table = [], False
    for line in tree.lines(DIGEST):
        if line.startswith(CONTROL_TABLE):
            in_table = True
        elif not line.startswith("|"):
            in_table = False
        elif in_table and not line.startswith("|---"):
            out.append(line.split("|")[1].strip())
    return out


# ------------------------------------------------------------------------------------------------ checking one entry


def has_word(text: str, word: str) -> bool:
    return re.search(rf"(?<!\w){re.escape(word)}(?!\w)", text) is not None


def is_record(value: str) -> bool:
    m = RECORD.match(value)
    try:
        return m is not None and datetime.date.fromisoformat(m.group(1)) is not None
    except ValueError:
        return False


def names_of(row_id: str) -> list[str]:
    """Each control a row's id names, in full: `AU-2 a, b` names AU-2 a and AU-2 b, `IA-5 j (10), (11)` the same way."""
    names: list[str] = []
    for part in row_id.split(", "):
        if CONTROL_ID.match(part) or not names:
            names.append(part)
        elif part.startswith("("):
            names.append(names[-1].rpartition("(")[0] + part)
        else:
            names.append(f"{names[0].partition(' ')[0]} {part}")
    return names


def check_web_test(tree: Tree, rel: str, title: str) -> str | None:
    """Why the pointer is wrong, or None: the file calls `it` or `test` with the title, outside a skipped group."""
    if rel not in tree.files:
        return f"file not found: {rel}"
    called = re.compile(rf"^(\s*)(?:it|test)\(\s*(['\"`]){re.escape(title)}\2", re.MULTILINE)
    call = called.search(tree.text(rel))
    if not call:
        return f"test not found in {rel}: {title}"
    indent = len(call.group(1).rsplit("\n", 1)[-1])
    for line in reversed(tree.text(rel)[: call.start()].splitlines()):  # out through the groups that hold it
        own = len(line) - len(line.lstrip())
        if line.strip() and own < indent:
            if WEB_SKIPPED_GROUP.match(line):
                return f"test is in a skipped group of {rel}: {title}"
            indent = own
    return None


def check_dotnet_test(tree: Tree, class_name: str, method: str) -> str | None:
    """Why the pointer is wrong, or None: the class declares the method, under a Fact or Theory that is not skipped."""
    # The attributes may stand on the method's own line. Nothing before the name may be a body that only calls it.
    declared = re.compile(rf"^(\s*)((?:\[.*\]\s*)?)public\b[^=(]*\b{re.escape(method)}\s*(?:<[^>]*>\s*)?\(")
    for rel in tree.test_classes.get(class_name, []):
        lines = tree.lines(rel)
        for n, line in enumerate(lines):
            m = declared.match(line)
            if not m:
                continue
            owner = next(
                (c.group(2) for c in map(CLASS_LINE.match, reversed(lines[:n])) if c and len(c.group(1)) < len(m.group(1))),
                None,
            )
            if owner != class_name:
                continue
            above = [m.group(2)]
            for previous in reversed(lines[:n]):  # up to the end of the member before it
                if previous.lstrip().startswith("//"):
                    continue
                if not previous.strip() or previous.rstrip()[-1] in "{};":
                    break
                above.append(previous)
            attributes = "\n".join(above)
            if not TEST_ATTRIBUTE.search(attributes):
                return "is not a test (no Fact or Theory attribute)"
            if re.search(r"\bSkip\s*=", attributes):
                return "is skipped"
            return None
    return "is in no test file"


def check_pointer(tree: Tree, kind: str, value: str, status: str) -> str | None:
    """Why the pointer does not resolve, or None."""
    if kind not in KINDS:
        return f"unknown evidence kind `{kind}`"
    if kind == "test":
        web = WEB_TEST.match(value)
        if web:
            return check_web_test(tree, *web.groups())
        name = TEST_NAME.match(value)
        if not name:
            return f"a test is `Class.Method` or `web/….test.tsx#title`: {value}"
        wrong = check_dotnet_test(tree, *name.groups())
        return f"test {value} {wrong}" if wrong else None
    if kind == "record":
        return None if is_record(value) else f"a record is `YYYY-MM-DD, what and where it is kept`: {value}"
    if kind == "owner":
        return None if value in tree.owner_lines else f"{value} is not a line of the owner's checklist in {SPEC}"
    # code, infra and doc are a path from the repository root, with what to look for in the file after a `#`.
    rel, _, member = value.partition("#")
    if kind == "infra" and not (member and rel.startswith("infra/")):
        return f"infra evidence is a file under infra/ and its resource, `infra/…#resource`: {value}"
    if kind == "infra" and not any(f.startswith("infra/") for f in tree.files):
        return "`infra` evidence cannot make a row met before infra/ exists" if status == "met" else None
    if kind in ("code", "infra") and rel.endswith(".md"):
        return f"a document is not {kind}, point at it as `doc`: {value}"
    if rel not in tree.files:
        return f"file not found: {rel}"
    if kind == "doc":
        if not rel.endswith(".md") or not member:
            return f"a doc is `path.md#Heading`: {value}"
        return None if member in tree.headings(rel) else f"no heading “{member}” in {rel}"
    text = tree.text(rel)
    if kind == "infra":  # a resource named only in a comment is not declared
        text = COMMENT.sub("", text)
    return None if not member or has_word(text, member) else f"“{member}” is not in {rel}"


def check_closer(tree: Tree, token: str) -> str | None:
    """Why a `closed_by` item is wrong, or None."""
    if token == "unplanned":
        return None
    if re.fullmatch(r"O\d+", token):
        return None if token in tree.owner_lines else f"{token} is not a line of the owner's checklist in {SPEC}"
    if token.startswith("classic "):
        row = token.removeprefix("classic ")
        starts = tree.lines(CLASSIC) if CLASSIC in tree.files else []
        if any(line.startswith(f"| ~~{row}~~ |") for line in starts):
            return f"{token} is built in {CLASSIC}: update the row for what it did"
        return None if any(line.startswith(f"| {row} |") for line in starts) else f"{token} is not a row of {CLASSIC}"
    pr = PR_TOKEN.match(token)
    if not pr:
        listed = token[0].isdigit() and any(line.startswith(f"| {token} |") for line in tree.lines(ROADMAP))
        return None if listed else f"{token} is not `<item> PR <n>`, a roadmap item, `classic <row>`, an owner's checklist line or `unplanned`"
    item, number, part = pr.groups()
    spec = tree.spec_of(item)
    if spec is None:
        return f"{token}: no single specification of {item} in Documents/specs"
    listed = tree.pull_requests(spec)
    # A part (8a) counts with its pull request, whose lines name it, until it is listed on a line of its own.
    ticked, says = listed.get(number + part) or listed.get(number) or (False, "")
    if not has_word(says, number + part):
        return f"{token} is not in the Progress list of {spec}"
    return f"{token} is ticked in {spec}: update the row for what it built" if ticked else None


def check_status(row: Row) -> list[str]:
    """D35's rules on what a status may claim, and the stricter ones listed in the README."""
    status, hands = row["status"], set(row["hands"])
    kinds = {kind for kind, _ in row.get("evidence", [])}
    others = sorted(hands - SOFTWARE)
    out = []
    if status == "met":
        if not hands & SOFTWARE:
            out.append("cannot be met: only the application or the hosting can meet a control; say `duty` and name the checklist line")
        elif others:
            out.append(f"cannot be met with a part for the {', '.join(others)}: say `partly` and name that part")
        if not kinds:
            out.append("is met with no evidence")
        elif "application" in hands and not kinds & {"test", "code"}:
            out.append("is met by the application without a test or code")
        elif "hosting" in hands and not kinds & {"infra", "record"}:
            out.append("is met by the hosting without a declared resource or a dated record")
        if "stops_at" in row or "closed_by" in row:
            out.append("is met, so nothing stops it: remove `stops_at` and `closed_by`")
    elif status in ("partly", "not-met"):
        if not hands & SOFTWARE:
            out.append(f"is {status} with no application or hosting part: say `duty`")
        out += [f"is {status} without `{field}`" for field in ("stops_at", "closed_by") if not row.get(field)]
        if status == "partly" and not kinds:
            out.append("is partly met with no evidence of the part that is")
    elif status == "duty":
        if hands & SOFTWARE:
            out.append("is a duty, so neither the application nor the hosting answers for it: say `partly` or `not-met`")
        if "owner" not in kinds:
            out.append("is a duty that names no line of the owner's checklist")
        if "stops_at" in row or "closed_by" in row:
            out.append("is a duty, which nothing closes: remove `stops_at` and `closed_by`")
    elif not row.get("stops_at"):
        out.append("is not applicable without `stops_at` saying when it would apply")
    return out


def check_row(tree: Tree, row: Row) -> list[str]:
    out = [f"unknown field `{key}`" for key in row if key not in FIELDS]
    missing = [key for key in REQUIRED if not row.get(key)]
    if missing:
        return out + [f"`{key}` is missing" for key in missing]
    for key, allowed in (("status", STATUSES), ("cloud", CLOUD)):
        if row[key] not in allowed:
            out.append(f"{key} `{row[key]}` is not one of {', '.join(sorted(allowed))}")
    unknown = [hand for hand in row["hands"] if hand not in HANDS]
    out += [f"hand `{hand}` is not one of {', '.join(sorted(HANDS))}" for hand in unknown]
    if len(set(row["hands"])) != len(row["hands"]):
        out.append("a hand is named twice")
    if row.get("evidence") == []:
        out.append("`evidence` has no pointer: leave the field out")
    if out:
        return out
    for cloud, hand in (("agency", "agency"), ("cso", "csa")):
        if row["cloud"] == cloud and hand not in row["hands"]:
            out.append(f"the cloud matrix gives it to the {cloud}, so `{hand}` is one of its hands")
    out += check_status(row)
    for kind, value in row.get("evidence", []):
        wrong = check_pointer(tree, kind, value, row["status"])
        if wrong:
            out.append(wrong)
    for token in row.get("closed_by", []):
        wrong = check_closer(tree, token)
        if wrong:
            out.append(f"closed_by: {wrong}")
    return out


# --------------------------------------------------------------------------------------------- checking the whole file


def check_verify_notes(tree: Tree, rows: list[Row]) -> list[str]:
    """Each VERIFY note of the digest that names a control shows as `verify` on one of the rows it names."""
    out = []
    for note in VERIFY_NOTE.finditer(tree.text(DIGEST)):
        named = [r for r in rows if any(has_word(note.group(1), name) for name in names_of(r.name))]
        if named and not any(r.get("verify") for r in named):
            line = tree.text(DIGEST).count("\n", 0, note.start()) + 1
            out.append(f"{MATRIX}: {named[0].name}: the digest's VERIFY note ({DIGEST}:{line}) is not in its `verify`")
    return out


def check(tree: Tree) -> tuple[list[Row], list[str]]:
    rows, errors = parse_matrix(tree.text(MATRIX))
    wanted = digest_ids(tree)
    if not wanted:
        errors.append(f"{DIGEST}: no table headed `{CONTROL_TABLE}`")
    seen: set[str] = set()
    for row in rows:
        at = f"{MATRIX}:{row.line}: {row.name}"
        if row.name in seen:
            errors.append(f"{at}: is in the matrix twice")
        elif row.name not in wanted:
            errors.append(f"{at}: is not a control of the digest")
        seen.add(row.name)
        if not row.unread:
            errors += [f"{at}: {problem}" for problem in check_row(tree, row)]
    errors += [f"{MATRIX}: {control}: is in the digest and not in the matrix" for control in wanted if control not in seen]
    return rows, errors + check_verify_notes(tree, rows)


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--root", default=str(ROOT))
    args = ap.parse_args(argv)
    tree = Tree(pathlib.Path(args.root).resolve())
    absent = [f for f in (MATRIX, DIGEST, SPEC, ROADMAP) if f not in tree.files]
    if absent:
        for f in absent:
            print(f"{f}: file not found")
        return 1
    rows, errors = check(tree)
    for e in errors:
        print(e)
    if errors:
        print(f"{len(errors)} problem(s) in {MATRIX}.", file=sys.stderr)
        return 1
    counts = Counter(row["status"] for row in rows)
    summary = ", ".join(f"{counts[s]} {s}" for s in ("met", "partly", "not-met", "duty", "not-applicable"))
    print(f"Checked {len(rows)} controls: every pointer resolves ({summary}).")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
