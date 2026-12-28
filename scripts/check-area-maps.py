#!/usr/bin/env python3
"""Checks that what Documents/area-maps/*.md and Documents/core-files-digest.md cite still exists.

Run from anywhere: python3 scripts/check-area-maps.py [--root DIR] [FILE.md ...]

For every cited:
  * file path (a backticked span ending in a known extension, or a directory ending in "/"):
    it exists, found by its full path from the repository root or as the tail of a longer path;
  * line range (`path:A-B`, "`path` ... lines A-B", or a table row `| `path` | A-B | ... |`, or a
    digest row `| A-B | ... |` under a `## `path`` heading): the range lies within the file;
  * member (a backticked name in the Members column, or the Member column of the digest):
    the name appears inside the row's range; and a member given a line, `Name (N)` or `Name N`,
    appears within a few lines of N;
  * file length (`## `path` (1,415 lines)` in the digest): it is the file's line count;
  * /api/v1 route: some endpoint of Modules.Records.UI/Api declares it (route groups and
    route templates are joined; parameter names and constraints are ignored).

Prose is checked too: after `path:A-B`, or a later bare `:A-B`, a parenthesis that only lists members
(`(`Foo`, `Bar()`: what they do)`) must find each inside that range. A route is built from the literals of one
source file (a group plus a template, each used once).

A run of the default documents also fails when two tracked paths differ only in case: Windows and macOS hold one
file of such a pair, and an import of one script module can resolve to the other (`Foo.tsx` beside `foo.ts`).

Exits 1 and prints one line per problem; plain Python 3, no dependencies beyond git.
"""

from __future__ import annotations

import argparse
import functools
import os
import pathlib
import re
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parents[1]
DOCS = ["Documents/area-maps/*.md", "Documents/core-files-digest.md"]
SKIP_DIRS = {".git", "node_modules", "bin", "obj", ".vs", "dist", "TestResults"}
# Review sub-agents work in git worktrees under here; their stale copies must not be indexed.
SKIP_PATHS = {".claude/worktrees"}
EXTENSIONS = r"cs|razor|md|py|ts|tsx|js|yml|yaml|json|tsv|sh|csproj|sql"
NEAR = 3  # lines either side of a cited member line
# An import names these without the extension, so their names must differ by more than case.
MODULE_EXTENSIONS = re.compile(r"\.(?:tsx?|jsx?|[cm][tj]s)$")

SPAN = re.compile(r"`([^`]+)`")
FILE_SPAN = re.compile(rf"^([\w./\-]+\.(?:{EXTENSIONS}))(?::(\d+)(?:-(\d+))?)?$")
DIR_SPAN = re.compile(r"^[\w.\-]+(?:/[\w.\-]+)*/$")
RANGE_CELL = re.compile(r"^(\d[\d,]*)(?:-(\d[\d,]*))?$")
LINES_PHRASE = re.compile(r"\blines? (\d+)-(\d+)")
MEMBER_NAME = re.compile(r"^[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*(?:<\w+(?:,\s*\w+)*>)?$")
MEMBER_LINE = re.compile(r"^\s*\(?\s*(\d+)\b")  # text right after a member: " (642)", " 484", " (24; ..."
HEADING_FILE = re.compile(rf"^#+\s.*?`([\w./\-]+\.(?:{EXTENSIONS}))`(?:\s*\(([\d,]+) lines\))?")
ROUTE = re.compile(r"/api/v1(/[A-Za-z0-9_{}:/.\-]*)?")


class Tree:
    """The repository's files, read once."""

    def __init__(self, root: pathlib.Path):
        self.root = root
        self.files: set[str] = set()
        self.dirs: set[str] = set()
        for base, dirs, names in os.walk(root):
            rel_base = pathlib.Path(base).relative_to(root).as_posix()
            # Index only this checkout's own files: skip a nested git worktree or checkout
            # (a directory holding a `.git` file or directory) and the worktrees folder.
            dirs[:] = [
                d for d in dirs
                if d not in SKIP_DIRS
                and (d if rel_base == "." else f"{rel_base}/{d}") not in SKIP_PATHS
                and not os.path.lexists(os.path.join(base, d, ".git"))
            ]
            for d in dirs:
                self.dirs.add(d if rel_base == "." else f"{rel_base}/{d}")
            for n in names:
                self.files.add(n if rel_base == "." else f"{rel_base}/{n}")

    def resolve(self, span: str) -> list[str]:
        if span in self.files:
            return [span]
        return sorted(f for f in self.files if f.endswith("/" + span))

    def resolve_dir(self, span: str) -> bool:
        d = span.rstrip("/")
        return d in self.dirs or any(x.endswith("/" + d) for x in self.dirs)

    @functools.lru_cache(maxsize=None)
    def lines(self, rel: str) -> list[str]:
        return (self.root / rel).read_text(encoding="utf-8", errors="replace").splitlines()

    @functools.lru_cache(maxsize=None)
    def routes(self) -> tuple[frozenset[str], ...]:
        """Per source file of the HTTP API, its path literals as '/x/{}' (parameter names and constraints removed)."""
        out = []
        for f in sorted(self.files):
            if f.startswith("Modules.Records.UI/Api/") and f.endswith(".cs"):
                text = "\n".join(self.lines(f))
                out.append(frozenset(norm_route(lit) for lit in re.findall(r'"(/[^"\s]*|)"', text)))
        return tuple(out)


def norm_route(route: str) -> str:
    route = re.sub(r"\{[^}]*\}", "{}", route)
    return route.rstrip("/") or ""


def route_exists(route: str, per_file: tuple[frozenset[str], ...]) -> bool:
    """True when one API source file declares the route: a literal, or a group literal plus a template (at most three pieces)."""
    route = norm_route(route)
    if route == "":
        return False

    def can_build(rest: str, literals: frozenset[str], used: frozenset[str]) -> bool:
        if rest == "":
            return True
        if len(used) == 3:
            return False
        return any(
            lit and lit not in used and rest.startswith(lit) and can_build(rest[len(lit):], literals, used | {lit})
            for lit in literals
        )

    return any(can_build(route, literals, frozenset()) for literals in per_file)


def to_int(s: str) -> int:
    return int(s.replace(",", ""))


def member_in(lines: list[str], name: str, lo: int, hi: int) -> bool:
    word = re.compile(rf"(?<![\w]){re.escape(name)}(?![\w])")
    return any(word.search(lines[i - 1]) for i in range(max(lo, 1), min(hi, len(lines)) + 1))


def clean_member(raw: str) -> str | None:
    raw = re.sub(r"\(.*\)$", "", raw)  # `Foo()` and `Foo(int)` name Foo
    if not MEMBER_NAME.match(raw):
        return None
    return re.sub(r"<.*>$", "", raw).split(".")[-1]


def member_list(inner: str) -> str | None:
    """The text of a parenthesis when it only lists members (code spans, commas, "and"), up to a colon that
    starts prose; None for any other wording, such as "(called from `Program`)"."""
    head = ""
    for tok in re.finditer(r"(`[^`]*`)|([^`])", inner):
        if tok.group(2) == ":":
            break
        head += tok.group(0)
    residue = re.sub(r"`[^`]*`", "", head)
    if "`" not in head or not re.fullmatch(r"[\s,]*(?:and[\s,]*)*", residue):
        return None
    return head


def members_of(cell: str) -> list[tuple[str, int | None]]:
    """Backticked member names of a cell, each with the line cited right after it, if any."""
    out: list[tuple[str, int | None]] = []
    for m in SPAN.finditer(cell):
        if FILE_SPAN.match(m.group(1)) or DIR_SPAN.match(m.group(1)):
            continue
        name = clean_member(m.group(1))
        if name is None:
            continue
        after = MEMBER_LINE.match(cell[m.end():])
        out.append((name, int(after.group(1)) if after else None))
    return out


def split_row(line: str) -> list[str]:
    return [c.strip().replace("**", "") for c in line.strip().strip("|").split("|")]


def case_collisions(paths: list[str]) -> list[str]:
    """One line per pair of tracked files, directories or script modules whose names differ only in case."""
    paths_seen: dict[str, str] = {}  # files and folders together: a disk holds one name for both
    modules_seen: dict[str, str] = {}
    errors: dict[str, None] = {}  # ordered, without repeats

    def see(seen: dict[str, str], kind: str, name: str) -> None:
        first = seen.setdefault(name.lower(), name)
        if first != name:
            errors[f"{kind} differ only in case: {first} and {name}"] = None

    for path in sorted(paths):
        parts = path.split("/")
        for i in range(1, len(parts) + 1):
            see(paths_seen, "paths", "/".join(parts[:i]))
        if MODULE_EXTENSIONS.search(path):
            module = MODULE_EXTENSIONS.sub("", path)
            see(modules_seen, "module names", module)
            folder, _, name = module.rpartition("/")
            if name == "index" and folder:  # an import of the folder names it too
                see(modules_seen, "module names", folder)
    return list(errors)


def tracked_paths(root: pathlib.Path) -> list[str]:
    out = subprocess.run(["git", "-C", str(root), "ls-files", "-z"], capture_output=True, check=True).stdout
    return [p for p in out.decode("utf-8").split("\0") if p]


def check_text(doc: str, text: str, tree: Tree) -> list[str]:
    errors: list[str] = []
    here_file: str | None = None  # the digest's current section file
    lines_of_doc = text.splitlines()

    def err(n: int, msg: str) -> None:
        errors.append(f"{doc}:{n}: {msg}")

    def file_for(n: int, span: str) -> list[str]:
        found = tree.resolve(span)
        if not found:
            err(n, f"file not found: {span}")
        return found

    def check_range(n: int, span: str, found: list[str], lo: int, hi: int) -> list[str]:
        """Candidates that hold the range; reports when none does."""
        ok = [f for f in found if 1 <= lo <= hi <= len(tree.lines(f))]
        if not ok:
            sizes = ", ".join(f"{f} has {len(tree.lines(f))} lines" for f in found)
            err(n, f"range {lo}-{hi} is outside {span} ({sizes})")
        return ok

    def check_members(n: int, members, candidates: list[str], lo: int | None, hi: int | None, row_file: str) -> None:
        for name, at in members:
            if at is not None and not any(
                member_in(tree.lines(f), name, at - NEAR, at + NEAR) for f in candidates
            ):
                err(n, f"`{name}` is not at or near line {at} of {row_file}")
            if lo is not None and not any(member_in(tree.lines(f), name, lo, hi) for f in candidates):
                err(n, f"`{name}` does not appear in lines {lo}-{hi} of {row_file}")

    for n, line in enumerate(lines_of_doc, 1):
        # --- routes
        for m in ROUTE.finditer(line):
            route = (m.group(1) or "").rstrip(".,;:)")
            if route and not route_exists(route, tree.routes()):
                err(n, f"route not found in Modules.Records.UI/Api: /api/v1{route}")

        # --- headings: the digest's section file and its stated length
        h = HEADING_FILE.match(line)
        if h:
            found = tree.resolve(h.group(1))
            here_file = found[0] if found else None
            if not found:
                err(n, f"file not found: {h.group(1)}")
            elif h.group(2) and to_int(h.group(2)) != len(tree.lines(found[0])):
                err(n, f"{h.group(1)} is {len(tree.lines(found[0]))} lines, not {h.group(2)}")
            continue
        if line.startswith("#"):
            here_file = None
            continue

        spans = list(SPAN.finditer(line))
        file_spans = [(m, FILE_SPAN.match(m.group(1))) for m in spans]
        file_spans = [(m, fm) for m, fm in file_spans if fm]

        # --- files and `path:A-B` anywhere in the line
        for m, fm in file_spans:
            if "*" in m.group(1):
                continue
            found = file_for(n, fm.group(1))
            if found and fm.group(2):
                lo = int(fm.group(2))
                hi = int(fm.group(3) or lo)
                check_range(n, fm.group(1), found, lo, hi)
        for m in spans:
            if DIR_SPAN.match(m.group(1)) and "/" in m.group(1).rstrip("/") + "/" and not tree.resolve_dir(m.group(1)):
                err(n, f"folder not found: {m.group(1)}")

        if line.lstrip().startswith("|"):
            cells = split_row(line)
            if all(re.fullmatch(r":?-+:?", c) for c in cells if c):
                continue
            # a map row: `file` | A-B | members | what
            first = FILE_SPAN.match(cells[0].strip("`")) if cells and cells[0].count("`") == 2 else None
            if first and len(cells) >= 3 and RANGE_CELL.match(cells[1]):
                found = tree.resolve(first.group(1))
                lo_s, hi_s = RANGE_CELL.match(cells[1]).groups()
                lo, hi = to_int(lo_s), to_int(hi_s or lo_s)
                cand = check_range(n, first.group(1), found, lo, hi) if found else []
                if cand:
                    check_members(n, members_of(cells[2]), cand, lo, hi, first.group(1))
                    for extra in cells[3:]:
                        check_members(n, [mb for mb in members_of(extra) if mb[1] is not None], cand, None, None, first.group(1))
                continue
            # a digest row: A-B | members | what, under a section heading
            if here_file and cells and RANGE_CELL.match(cells[0]):
                lo_s, hi_s = RANGE_CELL.match(cells[0]).groups()
                lo, hi = to_int(lo_s), to_int(hi_s or lo_s)
                if check_range(n, here_file, [here_file], lo, hi):
                    if len(cells) > 1:
                        check_members(n, members_of(cells[1]), [here_file], lo, hi, here_file)
                    for extra in cells[2:]:
                        check_members(n, [mb for mb in members_of(extra) if mb[1] is not None], [here_file], None, None, here_file)
                continue
            continue

        # --- prose: `path:A-B` or a later bare `:A-B` followed by (`Member`, ...): the members lie in the range
        cur: list[str] = []
        for i, m in enumerate(spans):
            fm = FILE_SPAN.match(m.group(1))
            bare = re.fullmatch(r":(\d+)-(\d+)", m.group(1))
            if fm and fm.group(2):
                cur, lo, hi = tree.resolve(fm.group(1)), int(fm.group(2)), int(fm.group(3) or fm.group(2))
            elif fm:
                cur = tree.resolve(fm.group(1))
                continue
            elif bare and cur:
                lo, hi = int(bare.group(1)), int(bare.group(2))
                check_range(n, f"{cur[0]} (continued)", cur, lo, hi)
            else:
                continue
            paren = re.match(r"\s*\(((?:`[^`]*`|[^)`])*)", line[m.end():])
            inner = member_list(paren.group(1)) if paren else None
            if inner is not None and cur:
                check_members(n, members_of(inner), [f for f in cur if 1 <= lo <= hi <= len(tree.lines(f))] or cur, lo, hi, cur[0])

        # --- prose: `path` ... lines A-B (the file named last before the phrase)
        for lm in LINES_PHRASE.finditer(line):
            before = [(m, fm) for m, fm in file_spans if m.end() <= lm.start()]
            if before:
                span = before[-1][1].group(1)
                found = tree.resolve(span)
                if found:
                    check_range(n, span, found, int(lm.group(1)), int(lm.group(2)))

    return errors


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--root", default=str(ROOT))
    ap.add_argument("files", nargs="*", help="Markdown files to check (default: the area maps and the digest)")
    args = ap.parse_args(argv)
    root = pathlib.Path(args.root).resolve()
    tree = Tree(root)
    docs: list[pathlib.Path] = []
    if args.files:
        docs = [pathlib.Path(f) for f in args.files]
    else:
        for pattern in DOCS:
            docs += sorted(root.glob(pattern))
    errors: list[str] = [] if args.files else case_collisions(tracked_paths(root))
    for d in docs:
        d = d if d.is_absolute() else pathlib.Path.cwd() / d
        rel = d.relative_to(root).as_posix() if root in d.parents else str(d)
        errors += check_text(rel, d.read_text(encoding="utf-8"), tree)
    for e in errors:
        print(e)
    if errors:
        print(f"{len(errors)} problem(s).", file=sys.stderr)
        return 1
    print(f"Checked {len(docs)} document(s): every cited path, range, member and route exists.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
