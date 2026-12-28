#!/usr/bin/env python3
"""Run the .NET tests a change touches, not the whole suite (CI runs that on the pull request).

Reads the files changed against a base (origin/master by default: the commits on this branch,
plus whatever is uncommitted or untracked), maps them to test projects and, where the folder and
class names allow it, to a FullyQualifiedName filter, then runs `dotnet test --no-build -c Release`
on only those. Build first (CLAUDE.md, "Build and test commands"), or pass --build.

    scripts/test-affected.py                 # what this branch and the working tree changed
    scripts/test-affected.py --dry-run       # print the plan, run nothing
    scripts/test-affected.py --base HEAD~1   # against another base
    scripts/test-affected.py --base A --head B   # the change from A to B (a merged PR: its parents)
    scripts/test-affected.py --full          # the whole solution, with the PostgreSQL tests
    scripts/test-affected.py -- --logger trx # arguments after -- go to every `dotnet test`

The mapping is by name, so it is not proof: a change to an aggregate can break a test whose name
never mentions it. CI's run on the pull request is the full run (the ship skill, "Verify locally");
--full is for diagnosing what only shows there.

How a changed file is mapped:

* Any change to a file of a .NET project also runs the tree-wide tests (TREE_WIDE: architecture,
  coverage, catalog and baseline tests), which check a rule over everything.
* A test file runs the classes declared in it (a partial class's other files with it). A test
  project's helper (no [Fact], [Theory] or attribute named like them in it) runs that whole
  project, and so does any test project that compiles the file as a link.
* A source file gives areas: the folders under its project that name one, deepest first
  (Incidents/Nibrs gives Nibrs, then Incident), then every area its file name holds
  (IncidentClosedEvent, ArrestConfiguration). Each test project that builds on the file's project
  runs the tests whose name holds the first of those it has tests filed under. A file that names
  no area (AppDbContext), and anything every request passes through (a pipeline behavior, a
  middleware), runs those projects whole.
* RecordsApi.cs, where each area registers its routes, is read by its changed lines: when every
  one is a registration (api.MapAuditApi();) those areas run, with the OpenAPI snapshot test;
  any other changed line runs the UI tests whole.
* A change under Shared.Infrastructure/Persistence (the contexts, entity configurations,
  migrations), or to anything named for PostgreSQL, also runs the Postgres test folders, the
  PostgreSQL tests filed elsewhere and the integration tests' Persistence folder (the migration
  set against the model), and the run goes through scripts/test-postgres.sh so they are not
  skipped. --postgres forces that (a changed query), --no-postgres leaves it out.
* A data file outside the projects (Documents/charges.tx.json, a .tsv, a spreadsheet) runs the
  projects whose code or tests name it, whole.
* A project file, or a file of a source project that is not code (a code table, seed data, a
  setting), runs the test projects that build on it whole; the solution, global.json or a
  Directory.*.props runs everything.
* Anything else (documents, skills, workflows, the front end, deploy scripts) runs no .NET test
  of its own; what was left out is listed. A script or web/e2e file runs PasswordLiteralsTests,
  which scans them.

A filter that selects no test fails the run: the mapping was wrong for that change, and saying
"passed" for nothing would hide it.
"""

from __future__ import annotations

import argparse
import os
import re
import subprocess
import sys
from dataclasses import dataclass, field
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parent.parent

# Test projects in the order they run: quickest first, so a failure shows early.
DOMAIN_TESTS = "Modules.Records.Domain.Tests"
APPLICATION_TESTS = "Modules.Records.Application.Tests"
INTEGRATION_TESTS = "Infrastructure.IntegrationTests"
UI_TESTS = "Modules.Records.UI.Tests"
API_TESTS = "Api.Tests"
TEST_PROJECTS = [API_TESTS, DOMAIN_TESTS, APPLICATION_TESTS, INTEGRATION_TESTS, UI_TESTS]

# A source project and the test projects that build on it (their project references, followed through).
# test_the_dependents_are_the_project_references_followed_through checks it against the project files.
DEPENDENTS = {
    "Modules.Records.Domain": [API_TESTS, DOMAIN_TESTS, APPLICATION_TESTS, INTEGRATION_TESTS, UI_TESTS],
    "Modules.Records.Application": [API_TESTS, APPLICATION_TESTS, INTEGRATION_TESTS, UI_TESTS],
    "Shared.Infrastructure": [API_TESTS, INTEGRATION_TESTS, UI_TESTS],
    "Modules.Records.UI": [UI_TESTS],
    "Api": [API_TESTS],
}

# The test projects with a Postgres folder (tests that need a real PostgreSQL).
POSTGRES_PROJECTS = [INTEGRATION_TESTS, UI_TESTS]
POSTGRES_FILTER = ".Postgres."
# With a persistence change: the tests of the model and its migration set, which run on SQLite too.
PERSISTENCE_FILTER = (INTEGRATION_TESTS, ".Persistence.")
POSTGRES_ATTRIBUTE = re.compile(r"\[\s*Postgres(?:Fact|Theory)\b")

# Files outside the projects that code or tests may read: looked up by name in the .cs and .csproj files.
DATA_EXTENSIONS = {".json", ".tsv", ".csv", ".xls", ".xlsx", ".xml", ".png", ".jpg", ".pdf", ".sql"}

# Folders whose files every request passes through: never narrowed to an area their name happens to hold.
CROSS_CUTTING_FOLDERS = {"behaviors", "middleware"}

# A registry line that is one area's own: api.MapAuditApi();
REGISTRATION = re.compile(r"^\w+\.Map(\w+)\(\);$")

SOURCE_EXTENSIONS = {".cs", ".razor", ".cshtml"}

# Files of a source project that no test reads.
PROSE_EXTENSIONS = {".md", ".txt"}

# [Fact], [Theory] and the attributes built on them ([PostgresFact]).
TEST_ATTRIBUTE = re.compile(r"\[\s*(?:\w+\.)*\w*(?:Fact|Theory)\b")
CLASS_DECLARATION = re.compile(
    r"^[ \t]*(?:(?:public|internal|private|protected|sealed|static|abstract|partial|file)\s+)*class\s+([A-Za-z_]\w*)", re.MULTILINE)
LINKED_FILE = re.compile(r'<Compile\s+Include="\.\.[\\/]([^"]+)"')

# Tests that hold the whole tree to a rule (reflection over every request or entity, or a scan of the source files),
# so no file's name leads to them. Every code change runs them. A term ending "Tests" picks up new classes so named.
TREE_WIDE = {
    DOMAIN_TESTS: ["CatalogTests"],
    APPLICATION_TESTS: ["CoverageTests", "CatalogTests", "BaselineTests"],
    INTEGRATION_TESTS: ["CoverageTests", "CatalogTests", "GuardTests", ".MigrationSetModelTests",
                        ".DomainEventRoundTripTests", ".PasswordLiteralsTests"],
    UI_TESTS: [".Architecture.", "CoverageTests", ".PagePermissionBaselineTests", ".OpenApiSnapshotTests",
               ".FormMarkupAccessibilityTests"],
}

# What the tests under scripts/ci read. CI runs them inside Build & unit tests, which a PR that changes only the other
# workflows skips, so for those this run is the only one before the merge.
SCRIPT_TESTED = ("scripts/ci/", "scripts/test-affected.py", "scripts/check-area-maps.py",
                 "scripts/check-cjis-evidence.py", "scripts/redo-migration.py", ".github/workflows/")

# Files outside the .NET projects that PasswordLiteralsTests scans. CI skips Build & Test on a PR that changes only
# web/ (web/openapi/ aside), so for web/e2e this run is the only one before the merge.
SCANNED_FOR_PASSWORDS = re.compile(r"^(web/e2e/.+\.ts|scripts/.+\.(sh|js|mjs|ts|py))$")

# What `dotnet test` prints when a filter selects nothing (it still exits 0).
NOTHING_MATCHED = "No test matches the given testcase filter"

# Changes to these build everything differently: no subset is safe.
BUILD_FILES = re.compile(
    r"(^|/)(Directory\.(Build|Packages)\.(props|targets)|global\.json|nuget\.config|[^/]+\.sln)$",
    re.IGNORECASE,
)

# Folders that say what kind of file it is, not which part of the product it belongs to.
GENERIC_FOLDERS = {
    "abstractions", "api", "architecture", "behaviors", "commands", "common", "components", "configurations",
    "domainevents", "domaininvariants", "dtos", "endpoints", "entities", "factories", "handlers", "helpers",
    "implementations", "infrastructure", "interop", "middleware", "migrations", "models", "pages", "persistence",
    "properties", "queries", "readmodels", "services", "settings", "shared", "testdata", "testinfrastructure",
    "validators", "valueobjects", "viewmodels", "wwwroot",
}

# Folder names that are not plurals, and areas the test projects file under a shorter name.
NOT_PLURAL = {"Nibrs", "Postgres", "Status", "Address", "Access", "Analysis"}
ALIASES = {"PropertyItem": "Property"}

# Files where each area adds a line of its own: mapped by the areas their changed lines name.
REGISTRIES = {"Modules.Records.UI/Api/RecordsApi.cs": ["OpenApi"]}

# More than this many filter terms for one project and the project runs whole: the command stays readable and
# the saving is gone by then anyway.
MAX_TERMS = 40

# Too short or too common in type names to select tests by.
MIN_AREA_LENGTH = 4


@dataclass
class Selection:
    """What to run in one test project: everything, or the tests whose name holds one of the terms."""

    whole: bool = False
    whole_reason: str = ""
    terms: list[str] = field(default_factory=list)
    # The tree-wide terms among them: they are fixed, so they don't count toward MAX_TERMS.
    fixed: int = 0

    def add_term(self, term: str) -> None:
        if term not in self.terms:
            self.terms.append(term)

    def run_whole(self, reason: str) -> None:
        self.whole = True
        self.whole_reason = self.whole_reason or reason

    @property
    def empty(self) -> bool:
        return not self.whole and not self.terms

    def filter(self) -> str | None:
        if self.whole or len(self.terms) - self.fixed > MAX_TERMS:
            return None
        return "|".join(f"FullyQualifiedName~{term}" for term in self.terms)


@dataclass
class Plan:
    full: bool = False
    full_reason: str = ""
    postgres: bool = False
    postgres_reason: str = ""
    # The filter terms added only because PostgreSQL is in the run, by project, so --no-postgres can take them out.
    postgres_terms: dict[str, list[str]] = field(default_factory=dict)
    selections: dict[str, Selection] = field(default_factory=dict)
    script_tests: bool = False
    left_out: list[str] = field(default_factory=list)

    def selection(self, project: str) -> Selection:
        return self.selections.setdefault(project, Selection())


def singular(word: str) -> str:
    """Incidents -> Incident, Properties -> Property; a word with no plural ending is returned as it is."""
    if word in NOT_PLURAL:
        return word
    if word.endswith("ies") and len(word) > 4:
        word = word[:-3] + "y"
    elif word.endswith("s") and not word.endswith("ss") and len(word) > 3:
        word = word[:-1]
    return ALIASES.get(word, word)


def class_name(path: PurePosixPath) -> str:
    """ReleaseCopyFlowTests.Issue.cs and Incidents.razor.cs name ReleaseCopyFlowTests and Incidents."""
    return path.name.split(".")[0]


class Repository:
    """The test tree as it is on disk: which names the test projects hold, so an area is only used if it selects something."""

    def __init__(self, root: Path, test_files: dict[str, list[str]] | None = None, areas: set[str] | None = None,
                 linked: dict[str, list[str]] | None = None):
        self.root = root
        self._test_files = test_files if test_files is not None else self._scan_tests()
        self.areas = areas if areas is not None else self._scan_areas()
        self.linked = linked if linked is not None else self._scan_links()

    def _scan_links(self) -> dict[str, list[str]]:
        """A file another test project compiles as a link (<Compile Include="..\\Other\\File.cs" />), and the projects that do."""
        links: dict[str, list[str]] = {}
        for project in TEST_PROJECTS:
            try:
                text = (self.root / project / f"{project}.csproj").read_text(encoding="utf-8", errors="replace")
            except OSError:
                continue
            for target in LINKED_FILE.findall(text):
                links.setdefault(target.replace("\\", "/"), []).append(project)
        return links

    def _scan_tests(self) -> dict[str, list[str]]:
        found: dict[str, list[str]] = {}
        for project in TEST_PROJECTS:
            base = self.root / project
            found[project] = sorted(
                p.relative_to(base).as_posix()
                for p in base.rglob("*.cs")
                if not {"bin", "obj"} & set(p.relative_to(base).parts)
            ) if base.is_dir() else []
        return found

    def _scan_areas(self) -> set[str]:
        """The product's areas: the feature folders of the application layer and of the test projects."""
        names: set[str] = set()
        for project in ["Modules.Records.Application", *TEST_PROJECTS]:
            base = self.root / project
            if not base.is_dir():
                continue
            for child in base.iterdir():
                if child.is_dir() and child.name not in {"bin", "obj"} and child.name.lower() not in GENERIC_FOLDERS:
                    names.add(singular(child.name))
        return {n for n in names if len(n) >= MIN_AREA_LENGTH}

    def postgres_classes(self, project: str) -> list[str]:
        """The classes with PostgreSQL tests that are not in a Postgres folder (the folder is selected by its name)."""
        found: list[str] = []
        for name in self._test_files.get(project, []):
            if "Postgres/" in name:
                continue
            try:
                text = (self.root / project / name).read_text(encoding="utf-8", errors="replace")
            except OSError:
                continue
            if POSTGRES_ATTRIBUTE.search(text):
                found += [c for c in CLASS_DECLARATION.findall(text) if c not in found]
        return found

    def readers(self, relative_path: str) -> list[str]:
        """The projects with a .cs or .csproj file that names this file (a seed file, a code table, a shared fixture)."""
        name = PurePosixPath(relative_path).name
        done = subprocess.run(["git", "grep", "-l", "-F", name, "--", "*.cs", "*.csproj"],
                              cwd=self.root, capture_output=True, text=True, check=False)
        tops = {line.split("/", 1)[0] for line in done.stdout.splitlines() if "/" in line}
        return sorted(t for t in tops if t in DEPENDENTS or t in TEST_PROJECTS)

    def holds(self, project: str, term: str) -> bool:
        """True when a test file's path in the project holds the term (a folder or a class named for it)."""
        return any(term in path for path in self._test_files.get(project, []))

    def test_classes(self, relative_path: str) -> list[str]:
        """
        The classes declared in a file that holds tests, by their own names: a file is often one part of a partial class
        named for another file, or holds several classes. Empty for a harness, a fixture or a helper (no test attribute).
        """
        try:
            text = (self.root / relative_path).read_text(encoding="utf-8", errors="replace")
        except OSError:
            return []
        if not TEST_ATTRIBUTE.search(text):
            return []
        return list(dict.fromkeys(CLASS_DECLARATION.findall(text)))


def areas_in(text: str, areas: set[str]) -> list[str]:
    """The areas a name or a line holds, longest first, without those that are only part of a longer one it holds."""
    # Sorted by name as well as length: a set's own order changes from one run to the next.
    held = sorted((a for a in areas if a in text), key=lambda a: (-len(a), a))
    return [a for i, a in enumerate(held) if not any(a in longer for longer in held[:i])]


def area_groups(path: PurePosixPath, areas: set[str]) -> list[list[str]]:
    """
    The areas a source file may belong to, most specific first: each folder that names one, from the deepest up, then
    together every area its own name holds (EvidenceStorageLocation is Evidence's and Location's). Empty for a file every
    request passes through.
    """
    folders = path.parts[1:-1]
    if any(folder.lower() in CROSS_CUTTING_FOLDERS for folder in folders):
        return []
    groups: list[list[str]] = []
    for folder in reversed(folders):
        name = singular(folder)
        if folder.lower() not in GENERIC_FOLDERS and len(name) >= MIN_AREA_LENGTH and [name] not in groups:
            groups.append([name])
    named = areas_in(path.name.rsplit(".", 1)[0], areas)
    if named:
        groups.append(named)
    return groups


def registry_areas(changed_lines: list[str] | None, areas: set[str]) -> list[str] | None:
    """
    The areas a registry's changed lines register, or None when a line is anything but one area's registration
    (wiring that every route shares, a comment): the change is then not one area's.
    """
    if not changed_lines:
        return None
    found: list[str] = []
    for line in changed_lines:
        registration = REGISTRATION.match(line)
        named = areas_in(registration.group(1), areas) if registration else []
        if not named:
            return None
        found += [a for a in named if a not in found]
    return found


def is_persistence(path: str) -> bool:
    lowered = path.lower()
    return (
        lowered.startswith("shared.infrastructure/persistence/")
        or "/migrations/" in lowered
        or "postgres" in lowered
        or lowered.endswith("datetimekindconvention.cs")
    )


def build_plan(changed: list[tuple[str, str]], repository: Repository, changed_lines=lambda path: None) -> Plan:
    """
    changed: (status, path) pairs as `git diff --name-status` gives them; a deleted file has status D.
    changed_lines: for a path, the lines the change added or removed (only asked of a registry).
    """
    plan = Plan()
    for status, raw in changed:
        path = PurePosixPath(raw)
        top = path.parts[0] if len(path.parts) > 1 else ""
        deleted = status.startswith("D")

        if BUILD_FILES.search(raw):
            plan.full = True
            plan.full_reason = plan.full_reason or f"{raw} changes how everything builds"
            continue

        if is_persistence(raw) and (top in DEPENDENTS or top in TEST_PROJECTS):
            plan.postgres = True
            plan.postgres_reason = plan.postgres_reason or raw

        if path.suffix == ".csproj" and top in DEPENDENTS:
            for project in DEPENDENTS[top]:
                plan.selection(project).run_whole(f"{raw} (the project they build on)")
            continue

        for project in repository.linked.get(raw, []):
            plan.selection(project).run_whole(f"{raw} (compiled into it as a link)")

        if top in TEST_PROJECTS:
            classes = [] if deleted or path.suffix != ".cs" else repository.test_classes(raw)
            if path.suffix != ".cs":
                plan.selection(top).run_whole(f"{raw} (a file the tests read)")
            elif deleted:
                plan.left_out.append(f"{raw} (deleted: nothing of it left to run)")
            elif classes:
                for name in classes:
                    plan.selection(top).add_term(f".{name}")
            else:
                plan.selection(top).run_whole(f"{raw} (shared by the project's tests)")
            continue

        if top in DEPENDENTS:
            if path.suffix in PROSE_EXTENSIONS:
                plan.left_out.append(raw)
                continue
            if raw in REGISTRIES:
                named = registry_areas(changed_lines(raw), repository.areas)
                candidates = [named] if named else []
                extra = REGISTRIES[raw]
            else:
                candidates = area_groups(path, repository.areas) if path.suffix in SOURCE_EXTENSIONS else []
                extra = []
            for project in DEPENDENTS[top]:
                # The most specific areas the project has tests filed under; for a registry, every area its lines name.
                chosen = next((held for group in candidates if (held := [a for a in group if repository.holds(project, a)])), None)
                if chosen:
                    for term in [*chosen, *extra]:
                        plan.selection(project).add_term(term)
                else:
                    plan.selection(project).run_whole(
                        f"{raw} (a file the code or the tests read)" if path.suffix not in SOURCE_EXTENSIONS
                        else f"{raw} (no test there is filed under its area)" if candidates
                        else f"{raw} (names no one area: every test may depend on it)")
            continue

        if raw == "web/openapi/v1.json":
            plan.selection(UI_TESTS).add_term("OpenApi")
            continue
        if raw.startswith(SCRIPT_TESTED):
            plan.script_tests = True
            continue
        readers = repository.readers(raw) if path.suffix.lower() in DATA_EXTENSIONS else []
        for reader in readers:
            for project in DEPENDENTS.get(reader, [reader]):
                plan.selection(project).run_whole(f"{raw} (read by {reader})")
        if not readers:
            plan.left_out.append(raw)

    if plan.full:
        plan.postgres, plan.postgres_reason = True, plan.postgres_reason or plan.full_reason
    if plan.postgres:
        add_postgres(plan, repository)
    return plan


def add_postgres(plan: Plan, repository: Repository) -> None:
    """Adds what a persistence change runs beyond its areas: the Postgres folders, PostgreSQL tests filed elsewhere, the model's own tests."""
    for project in POSTGRES_PROJECTS:
        terms = [POSTGRES_FILTER, *(f".{name}" for name in repository.postgres_classes(project))]
        if project == PERSISTENCE_FILTER[0]:
            terms.append(PERSISTENCE_FILTER[1])
        for term in terms:
            if term not in plan.selection(project).terms:
                plan.selection(project).add_term(term)
                plan.postgres_terms.setdefault(project, []).append(term)


def add_tree_wide(plan: Plan, repository: Repository, changed: list[tuple[str, str]]) -> None:
    """Adds the tree-wide tests when code changed, and the password scan when a script it reads did."""
    code = any(
        len(PurePosixPath(raw).parts) > 1 and PurePosixPath(raw).parts[0] in {*DEPENDENTS, *TEST_PROJECTS}
        and PurePosixPath(raw).suffix not in PROSE_EXTENSIONS
        for _, raw in changed
    )
    if code:
        for project, terms in TREE_WIDE.items():
            for term in terms:
                if repository.holds(project, term.strip(".")) and term not in plan.selection(project).terms:
                    plan.selection(project).add_term(term)
                    plan.selection(project).fixed += 1
    elif any(SCANNED_FOR_PASSWORDS.match(raw) for _, raw in changed):
        plan.selection(INTEGRATION_TESTS).add_term(".PasswordLiteralsTests")


def git(*args: str) -> str:
    done = subprocess.run(["git", *args], cwd=ROOT, capture_output=True, text=True, check=False)
    if done.returncode != 0:
        raise SystemExit(f"git {' '.join(args)} failed:\n{done.stderr.strip()}")
    return done.stdout


def changed_files(base: str, head: str | None) -> list[tuple[str, str]]:
    """Name and status of what changed from the merge base of `base` to `head`, or to the working tree."""
    if head:
        listing = git("diff", "--name-status", "--no-renames", f"{base}...{head}")
    else:
        merge_base = git("merge-base", base, "HEAD").strip()
        listing = git("diff", "--name-status", "--no-renames", merge_base)
    changed = [tuple(line.split("\t", 1)) for line in listing.splitlines() if "\t" in line]
    if not head:
        changed += [("A", name) for name in git("ls-files", "--others", "--exclude-standard").splitlines() if name]
    return sorted(set(changed), key=lambda pair: pair[1])  # type: ignore[arg-type]


def changed_lines(base: str, head: str | None, path: str) -> list[str]:
    """The lines a change added to or removed from one file, without the blank ones."""
    against = [f"{base}...{head}"] if head else [git("merge-base", base, "HEAD").strip()]
    patch = git("diff", "-U0", "--no-renames", *against, "--", path)
    return [
        line[1:].strip()
        for line in patch.splitlines()
        if line[:1] in "+-" and not line.startswith(("+++", "---")) and line[1:].strip()
    ]


def commands(plan: Plan, passthrough: list[str]) -> list[list[str]]:
    runner = ["scripts/test-postgres.sh"] if plan.postgres else ["dotnet", "test"]
    if plan.full:
        return [[*runner, "./Authority.Records.sln", "--no-build", "-c", "Release", *passthrough]]
    runs = []
    for project in TEST_PROJECTS:
        selection = plan.selections.get(project)
        if selection is None or selection.empty:
            continue
        command = [*runner, f"./{project}/{project}.csproj", "--no-build", "-c", "Release"]
        chosen = selection.filter()
        if chosen:
            command += ["--filter", chosen]
        runs.append([*command, *passthrough])
    return runs


def run(command: list[str]) -> tuple[int, bool]:
    """Runs a command, passing its output through; says whether `dotnet test` reported a filter that selected nothing."""
    nothing_matched = False
    with subprocess.Popen(
        command, cwd=ROOT, env=os.environ, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace",
    ) as process:
        assert process.stdout is not None
        for line in process.stdout:
            sys.stdout.write(line)
            sys.stdout.flush()
            nothing_matched = nothing_matched or NOTHING_MATCHED in line
    return process.returncode, nothing_matched


def describe(plan: Plan, changed: list[tuple[str, str]]) -> str:
    lines = [f"{len(changed)} changed file(s)."]
    if plan.full:
        lines.append(f"The whole solution: {plan.full_reason}.")
    else:
        for project in TEST_PROJECTS:
            selection = plan.selections.get(project)
            if selection is None or selection.empty:
                continue
            if selection.filter() is None:
                why = selection.whole_reason if selection.whole else "more areas than a filter is worth"
                lines.append(f"  {project}: every test ({why})")
            else:
                lines.append(f"  {project}: tests named for {', '.join(selection.terms)}")
        if not any(not s.empty for s in plan.selections.values()):
            lines.append("  No .NET test is filed under what changed.")
    if plan.postgres:
        lines.append(f"With the PostgreSQL tests (scripts/test-postgres.sh): {plan.postgres_reason or 'asked for'}.")
    if plan.script_tests:
        lines.append("  scripts/: the Python tests of the scripts.")
    if plan.left_out:
        shown = plan.left_out[:12]
        more = len(plan.left_out) - len(shown)
        lines.append("Not covered by a .NET test here: " + ", ".join(shown) + (f" and {more} more" if more > 0 else "") + ".")
        if any(name.startswith("web/") for name in plan.left_out):
            lines.append("  web/ changed: run the front end's own checks (npm run typecheck, lint and test in web/).")
    return "\n".join(lines)


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0], formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--base", default="origin/master", help="what to compare against (default: origin/master)")
    parser.add_argument("--head", help="compare base...HEAD-like to this commit instead of the working tree")
    parser.add_argument("--full", action="store_true", help="run the whole solution, with the PostgreSQL tests")
    parser.add_argument("--dry-run", "--list", action="store_true", dest="dry_run", help="print the plan and the commands; run nothing")
    parser.add_argument("--build", action="store_true", help="build the solution (Release) first")
    postgres = parser.add_mutually_exclusive_group()
    postgres.add_argument("--postgres", action="store_true", help="run the PostgreSQL tests whatever changed")
    postgres.add_argument("--no-postgres", action="store_true", help="never run the PostgreSQL tests")
    parser.add_argument("dotnet_args", nargs="*", help="after --: passed to every `dotnet test`")
    args = parser.parse_args(argv)

    changed = changed_files(args.base, args.head)
    repository = Repository(ROOT)
    plan = build_plan(changed, repository, lambda path: changed_lines(args.base, args.head, path))
    add_tree_wide(plan, repository, changed)
    if args.full:
        plan.full, plan.full_reason, plan.postgres = True, "--full", True
        plan.postgres_reason = plan.postgres_reason or "--full"
    if args.postgres and not plan.postgres:
        plan.postgres, plan.postgres_reason = True, "--postgres"
        add_postgres(plan, repository)
    if args.no_postgres:
        plan.postgres = False
        for project, terms in plan.postgres_terms.items():
            plan.selections[project].terms = [t for t in plan.selections[project].terms if t not in terms]

    print(describe(plan, changed))
    runs = commands(plan, args.dotnet_args)
    if plan.script_tests:
        runs.insert(0, [sys.executable, "-m", "unittest", "discover", "-s", "scripts/ci", "-p", "test_*.py"])
    if args.build and any(command[0] != sys.executable for command in runs):
        runs.insert(0, ["dotnet", "build", "./Authority.Records.sln", "--no-restore", "-c", "Release"])
    if not runs:
        return 0

    failed = []
    for command in runs:
        print("\n$ " + " ".join(f"'{part}'" if re.search(r"[|~ ]", part) else part for part in command), flush=True)
        if args.dry_run:
            continue
        code, nothing_matched = run(command)
        if nothing_matched:
            print("This filter selected no test, so nothing was checked: the mapping is wrong for this change. "
                  "Run that project without the filter.", file=sys.stderr)
        if code != 0 or nothing_matched:
            failed.append(command)
            if command[:2] == ["dotnet", "build"]:
                break
    if failed:
        print(f"\n{len(failed)} of {len(runs)} run(s) failed.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
