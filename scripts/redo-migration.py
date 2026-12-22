#!/usr/bin/env python3
"""Makes this branch's EF Core migration again on top of master's, or of the branch it is stacked on.

    git fetch origin master <their branch>
    git merge origin/master && git merge origin/<their branch>    # a snapshot conflict: keep either side, commit
    scripts/redo-migration.py --onto origin/<their branch>        # default: origin/master
    scripts/redo-migration.py --dry-run                           # says what it would redo

It takes the base's model snapshot, has `dotnet ef migrations add` write the migration again (a new timestamp and
designer file), and then puts the OLD migration file's text back under the new name, so nothing written by hand is lost:
SQL, data copies, helpers, comments, a custom Down. It compares the statements of Up and Down with what EF writes now.
If they differ by more than hand-written SQL and code, it says which statements to check and exits 2. It then moves
references to the old migration id, checks both snapshots against the model, and regenerates web/openapi/v1.json
(scripts/regen-snapshots.sh) if the branch changed it. It commits nothing: read `git diff HEAD` and commit.

It touches only a migration this branch added that neither origin/master nor the base has, and refuses a dirty tree.
Needs the .NET SDK and dotnet-ef; no database (the connection strings below are never opened).
"""

from __future__ import annotations

import argparse
import collections
import dataclasses
import datetime
import os
import pathlib
import re
import signal
import subprocess
import sys
import tempfile

PROJECT = "Shared.Infrastructure"
MIGRATIONS = f"{PROJECT}/Persistence/Migrations"
NAMESPACE = "Shared.Infrastructure.Persistence.Migrations"
OPENAPI = "web/openapi/v1.json"


@dataclasses.dataclass(frozen=True)
class MigrationSet:
    context: str
    folder: str  # under PROJECT, the --output-dir
    namespace: str

    @property
    def path(self) -> str:
        return f"{PROJECT}/{self.folder}"

    @property
    def snapshot(self) -> str:
        return f"{self.path}/{self.context}ModelSnapshot.cs"


SETS = (
    MigrationSet("AppDbContext", "Persistence/Migrations/Postgres", f"{NAMESPACE}.Postgres"),
    MigrationSet("AuthDbContext", "Persistence/Migrations/Auth/Postgres", f"{NAMESPACE}.Auth.Postgres"),
)

MIGRATION_FILE = re.compile(r"^(\d{14})_(\w+)\.cs$")


class Refusal(Exception):
    """Something a person has to settle; nothing is changed when it is raised."""


# ---------------------------------------------------------------------------------------------------------------- C#

# Comments, then every kind of string and character literal, so that braces and semicolons inside them are not read as code.
TOKEN = re.compile(
    r"""(?P<comment>//[^\n]*|/\*.*?\*/)
      | (?P<literal>\$*(?P<raw>"{3,}).*?(?P=raw)
                  | (?:\$@|@\$|@)"(?:[^"]|"")*"
                  | \$?"(?:\\.|[^"\\\n])*"
                  | '(?:\\.|[^'\\\n])+')
      | (?P<space>\s+)
      | (?P<word>\w+)
      | (?P<other>.)""",
    re.S | re.X,
)


def tokens(source: str) -> list[str]:
    """The source without comments and white space."""
    return [m.group() for m in TOKEN.finditer(source) if m.lastgroup not in ("comment", "space")]


def joined(parts: list[str]) -> str:
    text = ""
    for part in parts:
        if text and re.match(r"\w", text[-1]) and re.match(r"\w", part[0]):
            text += " "
        text += part
    return text


def statements(source: str, method: str) -> list[str]:
    """The top-level statements of `void <method>(...)`, each without comments or layout."""
    code = tokens(source)
    for start in range(len(code) - 2):
        if code[start] == "void" and code[start + 1] == method and code[start + 2] == "(":
            break
    else:
        return []
    at = code.index(")", start) + 1
    if code[at] == "=" and code[at + 1] == ">":
        return [joined(code[at + 2 : code.index(";", at)]) + ";"]
    if code[at] != "{":
        raise Refusal(f"cannot read the body of {method}")

    found, current, depth = [], [], 0
    for i in range(at + 1, len(code)):
        token = code[i]
        if token in "([{" and len(token) == 1:
            depth += 1
        elif token in ")]}" and len(token) == 1:
            if depth == 0:  # the method's own closing brace
                return found + ([joined(current)] if current else [])
            depth -= 1
        current.append(token)
        following = code[i + 1] if i + 1 < len(code) else ""
        if depth == 0 and (token == ";" or (token == "}" and following not in (";", "else", ")", ".", "catch", "finally"))):
            found.append(joined(current))
            current = []
    raise Refusal(f"cannot find the end of {method}")


def written_by_hand(statement: str) -> bool:
    """EF writes `migrationBuilder.<Operation>(...)` and never SQL, so SQL and other code are a person's."""
    return all(call == "Sql" for call in re.findall(r"\bmigrationBuilder\.(\w+)", statement))


@dataclasses.dataclass
class Comparison:
    by_hand: list[str]  # "Up: statement", carried over
    lacking: list[str]  # EF writes it now and the old file does not have it
    stale: list[str]  # the old file has it, EF no longer writes it, and it is not evidently by hand


def compare(old: str, generated: str) -> Comparison:
    result = Comparison([], [], [])
    for method in ("Up", "Down"):
        had, now = statements(old, method), statements(generated, method)
        extra = collections.Counter(had) - collections.Counter(now)
        for statement in had:
            if extra[statement] > 0:
                extra[statement] -= 1
                (result.by_hand if written_by_hand(statement) else result.stale).append(f"{method}: {statement}")
        missing = collections.Counter(now) - collections.Counter(had)
        result.lacking += [f"{method}: {statement}" for statement in missing.elements()]
    return result


# --------------------------------------------------------------------------------------------------------------- git


class Repo:
    def __init__(self, root: pathlib.Path):
        self.root = root

    def git(self, *args: str, check: bool = True) -> subprocess.CompletedProcess[bytes]:
        done = subprocess.run(["git", "-C", str(self.root), *args], capture_output=True)
        if check and done.returncode != 0:
            raise Refusal(f"git {' '.join(args)} failed: {done.stderr.decode(errors='replace').strip()}")
        return done

    def lines(self, *args: str) -> list[str]:
        return self.git(*args).stdout.decode().splitlines()

    def ids(self, ref: str, migrations: MigrationSet) -> set[str]:
        """The migrations of a set at a commit, as `<timestamp>_<name>`."""
        names = self.lines("ls-tree", "--name-only", ref, f"{migrations.path}/")
        return {m.group(1) + "_" + m.group(2) for n in names if (m := MIGRATION_FILE.match(n.rsplit("/", 1)[-1]))}

    def added_by_branch(self, master: str, migrations: MigrationSet) -> dict[str, str]:
        """Migrations added on this branch's first-parent line, not brought in by a merge, and the commit that added
        each. A branch cut from another's, or fast-forwarded to it, shares that line: see `also_on`."""
        added: dict[str, str] = {}
        for line in self.lines("rev-list", "--first-parent", "--parents", f"{master}..HEAD"):
            commit, first, *merged = line.split()
            paths = set(self.lines("diff", "--name-only", "--no-renames", "--diff-filter=A", first, commit, "--",
                                   migrations.path))
            for parent in merged:
                paths -= set(self.lines("ls-tree", "--name-only", parent, f"{migrations.path}/"))
            for path in paths:
                if m := MIGRATION_FILE.match(path.rsplit("/", 1)[-1]):
                    added.setdefault(m.group(1) + "_" + m.group(2), commit)
        return added

    def also_on(self, commit: str, master: str) -> list[str]:
        """Remote branches other than this one's own with a commit on their first-parent line: one this branch was cut
        from, or one cut from this one. A branch stacked behind, which merged this one, does not count."""
        current = self.git("symbolic-ref", "--quiet", "--short", "HEAD", check=False).stdout.decode().strip()
        refs = self.lines("for-each-ref", "--contains", commit, "--format=%(refname:short) %(symref)", "refs/remotes")
        names = [r.split(" ")[0] for r in refs if not r.split(" ", 1)[1].strip()]
        return [n for n in names if n.split("/", 1)[-1] != current
                and commit in self.lines("rev-list", "--first-parent", f"{master}..{n}")]


@dataclasses.dataclass
class Redo:
    migrations: MigrationSet
    old_id: str
    base_ids: set[str]

    @property
    def name(self) -> str:
        return self.old_id.split("_", 1)[1]


def plan(repo: Repo, onto: str, master: str, mine: frozenset[str] = frozenset()) -> list[Redo]:
    if repo.git("status", "--porcelain", "--untracked-files=all").stdout.strip():
        raise Refusal("the tree is not clean: commit or stash first (finish a merge by committing it). If a run of this "
                      f"script was cut off, do not commit what it left: undo it with `git checkout HEAD -- {MIGRATIONS}` "
                      f"and `git clean -fd {MIGRATIONS}` (which also deletes a migration you wrote and have not "
                      "committed), and check `git status` for an id it renamed elsewhere")
    for ref in (onto, master):
        if repo.git("rev-parse", "--verify", "--quiet", f"{ref}^{{commit}}", check=False).returncode != 0:
            raise Refusal(f"there is no commit called {ref} here: fetch it, or check the spelling")
    if repo.git("merge-base", "--is-ancestor", onto, "HEAD", check=False).returncode != 0:
        raise Refusal(f"merge {onto} into this branch first (on a model snapshot conflict keep either side: it is "
                      "replaced), commit, and run this again")

    redo = []
    for migrations in SETS:
        head, base = repo.ids("HEAD", migrations), repo.ids(onto, migrations)
        merged = repo.ids(master, migrations)
        if missing := merged - base:
            raise Refusal(f"{master} has {', '.join(sorted(missing))} and {onto} does not: merge {master} into "
                          f"{onto}'s branch first, or the snapshot would lose it")
        if dropped := base - head:
            raise Refusal(f"{onto} has {', '.join(sorted(dropped))} and this branch does not: put it back first")
        extra = head - base
        added = repo.added_by_branch(master, migrations)
        own = extra & added.keys()
        if foreign := extra - own:
            raise Refusal(f"{', '.join(sorted(foreign))} came in from another branch: pass that branch as --onto")
        if len(own) > 1:
            raise Refusal(f"this branch has {len(own)} {migrations.context} migrations ({', '.join(sorted(own))}); "
                          "this script redoes one per context (runbook, Migrations)")
        for old_id in own - mine:
            if others := repo.also_on(added[old_id], master):
                raise Refusal(f"{old_id} was added by {added[old_id][:8]}, which is also on {', '.join(others)}. If it "
                              "is that branch's, merge it and pass it as --onto. If it is this branch's (that one was "
                              f"built on top of yours), run again with --mine {old_id}")
        redo += [Redo(migrations, old_id, base) for old_id in own]
    return redo


# ---------------------------------------------------------------------------------------------------------------- EF


def run_ef(root: pathlib.Path, *args: str) -> None:
    env = os.environ | {
        "DefaultDatabaseProvider": "Postgres",
        "ConnectionStrings__PostgresAppConnection": "Host=unused;Database=unused_app",
        "ConnectionStrings__PostgresAuthConnection": "Host=unused;Database=unused_auth",
    }
    command = ["dotnet", "ef", *args, "--project", PROJECT, "--startup-project", PROJECT]
    try:
        # A fresh checkout, or a merge that changed a package, has nothing to build against yet; quick when it has.
        subprocess.run(["dotnet", "restore", PROJECT], cwd=root, capture_output=True)
        done = subprocess.run(command, cwd=root, env=env, capture_output=True, text=True)
    except FileNotFoundError:
        raise Refusal("the .NET SDK is not installed (scripts/run-local-demo.sh --sdk-only)") from None
    if done.returncode != 0:
        output = "\n".join((done.stdout + done.stderr).strip().splitlines()[-25:])
        raise Refusal(f"`{' '.join(command)}` failed:\n{output}\n(dotnet-ef: dotnet tool update --global dotnet-ef "
                      "--version 10.0.15, then put ~/.dotnet/tools on PATH)")


def later_than(new_id: str, others: set[str]) -> str:
    """`new_id`, or one a second after the latest of the others, so that it sorts last."""
    if not others or new_id > max(others):
        return new_id
    latest = datetime.datetime.strptime(max(others)[:14], "%Y%m%d%H%M%S")
    return f"{latest + datetime.timedelta(seconds=1):%Y%m%d%H%M%S}_{new_id.split('_', 1)[1]}"


def regenerate(repo: Repo, redo: Redo, onto: str, ef) -> tuple[str, Comparison, pathlib.Path]:
    migrations, folder = redo.migrations, repo.root / redo.migrations.path
    old_file = folder / f"{redo.old_id}.cs"
    old = old_file.read_bytes()
    (repo.root / migrations.snapshot).write_bytes(repo.git("show", f"{onto}:{migrations.snapshot}").stdout)
    # Without its designer the old class is no migration to EF, but the code still compiles with what it declares.
    (folder / f"{redo.old_id}.Designer.cs").unlink()
    ef(repo.root, "migrations", "add", redo.name, "--context", migrations.context, "--output-dir", migrations.folder,
       "--namespace", migrations.namespace)

    written = [m.group(1) + "_" + m.group(2) for p in folder.iterdir()
               if (m := MIGRATION_FILE.match(p.name)) and m.group(2) == redo.name and p.name != old_file.name]
    if len(written) != 1:
        raise Refusal(f"expected `migrations add` to write one {redo.name} file, found {written}")
    new_file, designer = folder / f"{written[0]}.cs", folder / f"{written[0]}.Designer.cs"
    generated = new_file.read_text(encoding="utf-8-sig")
    new_id = later_than(written[0], redo.base_ids)
    attribute = designer.read_bytes().replace(f'"{written[0]}"'.encode(), f'"{new_id}"'.encode())
    new_file.unlink()
    designer.unlink()
    (folder / f"{new_id}.Designer.cs").write_bytes(attribute)
    old_file.unlink()
    (folder / f"{new_id}.cs").write_bytes(old)

    fresh = pathlib.Path(tempfile.mkdtemp(prefix="redo-migration-")) / f"{new_id}.generated.cs"
    fresh.write_text(generated, encoding="utf-8")
    return new_id, compare(old.decode("utf-8-sig"), generated), fresh


def move_references(repo: Repo, old_id: str, new_id: str, renamed_in: list[str]) -> None:
    """Tests, area maps and documents that name the migration by its full id. Each is noted before it is written, so
    that a failure part of the way can put it back."""
    found = repo.git("grep", "-lIzF", "--untracked", old_id, check=False).stdout.decode().split("\0")
    for name in filter(None, found):
        renamed_in.append(name)
        path = repo.root / name
        path.write_bytes(path.read_bytes().replace(old_id.encode(), new_id.encode()))


def names_of_base_migrations(repo: Repo, redo: Redo, onto: str) -> list[str]:
    """Lines in the branch's own tests of migrations that name a base migration, as a test of "the one before mine" does."""
    changed = [f for f in repo.lines("diff", "--name-only", "--diff-filter=AM", f"{onto}...HEAD", "--", "*.cs")
               if not f.startswith(MIGRATIONS)]
    names = {i.split("_", 1)[1] for i in redo.base_ids}
    found = []
    for name in changed:
        path = repo.root / name
        if not path.is_file() or "Tests" not in name:
            continue
        text = path.read_text(encoding="utf-8-sig")
        if "Migrat" not in text:  # many migrations are named like a table or a type
            continue
        for number, line in enumerate(text.splitlines(), 1):
            if any(f'"{n}"' in line or f"nameof({n})" in line for n in names):
                found.append(f"{name}:{number}: {line.strip()}")
    return found


def changes_openapi(repo: Repo, onto: str, master: str) -> bool:
    """Whether the tree differs from the base there, or a commit of the branch's own wrote it: a conflict settled by
    keeping the base's copy leaves no difference."""
    if repo.git("diff", "--quiet", f"{onto}...HEAD", "--", OPENAPI, check=False).returncode == 1:
        return True
    return bool(repo.lines("rev-list", "--first-parent", "--no-merges", f"{master}..HEAD", "--", OPENAPI))


def shorten(statement: str) -> str:
    return statement if len(statement) <= 200 else statement[:197] + "..."


def run(root: pathlib.Path, onto: str, master: str, *, dry_run: bool = False, openapi: bool = True, ef=run_ef,
        say=print, mine: frozenset[str] = frozenset()) -> int:
    repo = Repo(root)
    redos = plan(repo, onto, master, mine)
    if not redos:
        say(f"Nothing to redo: this branch adds no migration that {onto} lacks.")
        return 0
    for redo in redos:
        say(f"{redo.migrations.context}: {redo.old_id} will be made again on top of "
            f"{max(redo.base_ids, default='nothing')} ({onto}).")
    if dry_run:
        return 0

    check_these = False
    renamed_in: list[str] = []
    try:
        results = [(redo, *regenerate(repo, redo, onto, ef)) for redo in redos]
        for redo, new_id, _, _ in results:
            move_references(repo, redo.old_id, new_id, renamed_in)

        say("Checking both snapshots against the model...")
        for migrations in SETS:
            ef(root, "migrations", "has-pending-model-changes", "--context", migrations.context)
        for redo, new_id, _, _ in results:
            later = {i for i in repo.ids("HEAD", redo.migrations) - {redo.old_id} if i >= new_id}
            if later:
                raise Refusal(f"{new_id} does not sort last: {', '.join(sorted(later))}")
    except BaseException:
        # The tree was clean at the start, so all of this is the script's own. Files under MIGRATIONS may be new.
        outside = [name for name in renamed_in if not name.startswith(MIGRATIONS)]
        repo.git("checkout", "-q", "HEAD", "--", MIGRATIONS, *outside)
        repo.git("clean", "-qfd", "--", MIGRATIONS)
        raise
    say("Both snapshots match the model, and the new migration sorts last.")
    for name in sorted(set(renamed_in)):
        say(f"Renamed the id in {name}")

    for redo, new_id, comparison, fresh in results:
        say(f"\n{redo.old_id} is now {redo.migrations.path}/{new_id}.cs, the old file's text unchanged.")
        if comparison.by_hand:
            say(f"  Carried over {len(comparison.by_hand)} hand-written statement(s); they now run after the base's "
                "migrations, so read them against what those change:")
            for statement in comparison.by_hand:
                say(f"    {shorten(statement)}")
        if comparison.lacking or comparison.stale:
            check_these = True
            say("  CHECK BEFORE COMMITTING. The file was kept as you had it; EF now writes it differently.")
            for heading, found in (("EF writes these and the file lacks them (add each, unless you left it out on "
                                    "purpose)", comparison.lacking),
                                   ("The file has these and EF no longer writes them (remove each, unless you wrote it "
                                    "by hand)", comparison.stale)):
                if found:
                    say(f"  {heading}:")
                    for statement in found:
                        say(f"    {shorten(statement)}")
            say(f"  What EF writes now: {fresh}")
        if lines := names_of_base_migrations(repo, redo, onto):
            say("  These lines name a base migration; if they mean the one before yours, it may have changed:")
            for line in lines:
                say(f"    {line}")

    if openapi and changes_openapi(repo, onto, master):
        say(f"\nThe branch changes {OPENAPI}: regenerating it (scripts/regen-snapshots.sh)...")
        if subprocess.run(["scripts/regen-snapshots.sh"], cwd=root).returncode != 0:
            say(f"  CHECK BEFORE COMMITTING: scripts/regen-snapshots.sh failed; {OPENAPI} is as it was or half done.")
            check_these = True

    say("\nNothing is committed. Read `git diff HEAD --stat` (and `git status` for the new files), then commit.")
    return 2 if check_these else 0


def main(argv: list[str], root: pathlib.Path = pathlib.Path(__file__).resolve().parents[1], ef=run_ef) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--onto", default="origin/master", help="the branch this one is stacked on (merged already)")
    parser.add_argument("--master", default="origin/master", help="what is already merged, never touched")
    parser.add_argument("--mine", action="append", default=[], metavar="ID",
                        help="a migration of yours whose commit another branch also holds")
    parser.add_argument("--dry-run", action="store_true", help="say what would be redone, change nothing")
    parser.add_argument("--no-openapi", action="store_true", help=f"leave {OPENAPI} alone")
    args = parser.parse_args(argv)
    # A timeout sends SIGTERM, which raises nothing by itself: make it unwind, so that the tree is put back.
    signal.signal(signal.SIGTERM, lambda number, frame: sys.exit(128 + number))
    try:
        if args.master == "origin/master" and Repo(root).git("fetch", "-q", "origin", "master", check=False).returncode:
            print("warning: could not fetch origin/master; using the copy here", file=sys.stderr)
        return run(root, args.onto, args.master, dry_run=args.dry_run, openapi=not args.no_openapi,
                   mine=frozenset(args.mine), ef=ef)
    except Refusal as refusal:
        print(f"redo-migration: {refusal}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
