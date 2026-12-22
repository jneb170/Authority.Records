"""Tests for scripts/redo-migration.py: python3 -m unittest scripts/ci/test_redo_migration.py.

A temporary git repository stands for the solution and `FakeEf` for `dotnet ef`, so no SDK is needed. The worked
example is `test_hand_written_sql_is_carried_over`: a branch whose migration holds raw SQL, a data copy in a loop, a
comment and a helper, stacked on a branch that added a migration of its own.
"""

from __future__ import annotations

import contextlib
import importlib.util
import io
import pathlib
import signal
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

ROOT = pathlib.Path(__file__).resolve().parents[2]
_spec = importlib.util.spec_from_file_location("redo_migration", ROOT / "scripts/redo-migration.py")
rm = importlib.util.module_from_spec(_spec)
sys.modules[_spec.name] = rm
_spec.loader.exec_module(rm)

APP = rm.SETS[0]
MINE = "20260102000000_AddMine"
THEIRS = "20260103000000_AddTheirs"

ADD = 'migrationBuilder.AddColumn<bool>(\n    name: "Mine",\n    table: "T",\n    type: "boolean",\n    nullable: true);'
DROP = 'migrationBuilder.DropColumn(\n    name: "Mine",\n    table: "T");'
COPY = 'migrationBuilder.Sql("""UPDATE "T" SET "Mine" = true; -- {not code}""");'
LOOP = 'foreach (var column in Columns)\n{\n    migrationBuilder.Sql($"ALTER TABLE \\"T\\" ALTER COLUMN \\"{column}\\" SET DEFAULT false;");\n}'


def migration(name: str, up: list[str], down: list[str], extra: str = "") -> str:
    def body(statements):
        return "".join(f"            {s}\n" for s in statements)

    return (
        "\ufeffusing Microsoft.EntityFrameworkCore.Migrations;\n\n"
        f"namespace {APP.namespace}\n{{\n    public partial class {name} : Migration\n    {{\n{extra}"
        "        protected override void Up(MigrationBuilder migrationBuilder)\n        {\n"
        f"{body(up)}        }}\n\n"
        "        protected override void Down(MigrationBuilder migrationBuilder)\n        {\n"
        f"{body(down)}        }}\n    }}\n}}\n"
    )


class FakeEf:
    """`migrations add` writes what EF would, and `has-pending-model-changes` reads the snapshot."""

    def __init__(self, up=(ADD,), down=(DROP,), stamp="20260104000000", fail=False, pending=False):
        self.up, self.down, self.stamp, self.fail = list(up), list(down), stamp, fail
        self.pending = pending
        self.snapshot_given_to_add = None

    def __call__(self, root: pathlib.Path, *args: str) -> None:
        snapshot = root / APP.snapshot
        if args[:2] == ("migrations", "add"):
            name, folder = args[2], root / APP.path
            self.snapshot_given_to_add = snapshot.read_text()
            if self.fail:
                raise rm.Refusal("the build failed")
            (folder / f"{self.stamp}_{name}.cs").write_text(migration(name, self.up, self.down), encoding="utf-8")
            (folder / f"{self.stamp}_{name}.Designer.cs").write_text(f'[Migration("{self.stamp}_{name}")]\n')
            snapshot.write_text(self.snapshot_given_to_add + "Mine\n")
        elif self.pending:
            raise rm.Refusal("the model has pending changes")


class Redo(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = pathlib.Path(directory.name)
        self.git("init", "-q", "-b", "master")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", "user.name", "Test")
        self.git("config", "core.autocrlf", "false")
        self.write(APP.snapshot, "Base\n")
        self.add_migration("20260101000000_Initial", "// initial\n")
        self.write(rm.SETS[1].snapshot, "Auth\n")
        self.commit("base")
        self.said: list[str] = []

    def git(self, *args):
        subprocess.run(["git", "-C", str(self.root), *args], check=True, capture_output=True)

    def write(self, path, text):
        target = self.root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8")

    def read(self, path):
        return (self.root / path).read_text(encoding="utf-8")

    def commit(self, message):
        self.git("add", "-A")
        self.git("commit", "-q", "-m", message)

    def add_migration(self, migration_id, text, snapshot_line=None):
        self.write(f"{APP.path}/{migration_id}.cs", text)
        self.write(f"{APP.path}/{migration_id}.Designer.cs", f'[Migration("{migration_id}")]\n')
        if snapshot_line:
            self.write(APP.snapshot, self.read(APP.snapshot) + snapshot_line + "\n")

    def stack(self, mine: str, *, theirs_in_master=False):
        """`mine` adds a migration, another branch adds one too, and mine merges it, keeping its own snapshot."""
        self.git("checkout", "-q", "-b", "theirs")
        self.add_migration(THEIRS, "// theirs\n", "Theirs")
        self.commit("theirs")
        self.git("checkout", "-q", "-b", "mine", "master")
        self.add_migration(MINE, mine, "Mine")
        self.write("Tests/CopyTests.cs", f'// IMigrator\nconst string Mine = "{MINE}";\nconst string Before = "Initial";\n')
        self.commit("mine")
        if theirs_in_master:
            self.git("checkout", "-q", "master")
            self.git("merge", "-q", "--no-ff", "theirs", "-m", "merge theirs")
            self.git("checkout", "-q", "mine")
        self.git("merge", "-q", "--no-ff", "-X", "ours", "master" if theirs_in_master else "theirs", "-m", "stack")

    def run_it(self, ef, onto="theirs", master="master", **kwargs):
        return rm.run(self.root, onto, master, openapi=False, ef=ef, say=self.said.append, **kwargs)

    def files(self):
        return sorted(p.name for p in (self.root / APP.path).iterdir())

    def test_hand_written_sql_is_carried_over(self):
        helper = '        // Why the copy: the old column goes next release.\n        private static readonly string[] Columns = ["A"];\n\n'
        old = migration("AddMine", [ADD, COPY, LOOP], [DROP], helper)
        self.stack(old)
        ef = FakeEf()

        self.assertEqual(self.run_it(ef), 0, "\n".join(self.said))

        new = "20260104000000_AddMine"
        self.assertEqual(ef.snapshot_given_to_add, "Base\nTheirs\n", "EF starts from the base's snapshot")
        self.assertEqual(self.read(APP.snapshot), "Base\nTheirs\nMine\n")
        self.assertEqual(self.read(f"{APP.path}/{new}.cs"), old)
        self.assertEqual(self.read(f"{APP.path}/{new}.Designer.cs"), f'[Migration("{new}")]\n')
        self.assertNotIn(f"{MINE}.cs", self.files())
        self.assertNotIn(f"{MINE}.Designer.cs", self.files())
        self.assertIn(f'const string Mine = "{new}";', self.read("Tests/CopyTests.cs"))
        said = "\n".join(self.said)
        self.assertIn("Carried over 2 hand-written statement(s)", said)
        self.assertNotIn("CHECK BEFORE COMMITTING", said)
        self.assertIn('const string Before = "Initial";', said, "the test naming the migration before is pointed out")

    def test_a_generated_statement_left_out_on_purpose_is_named(self):
        old = migration("AddMine", [COPY], [DROP])
        self.stack(old)

        self.assertEqual(self.run_it(FakeEf()), 2)

        self.assertEqual(self.read(f"{APP.path}/20260104000000_AddMine.cs"), old)
        said = "\n".join(self.said)
        self.assertIn('Up: migrationBuilder.AddColumn<bool>(name:"Mine"', said)
        self.assertIn("EF writes these and the file lacks them", said)

    def test_a_generated_statement_the_base_made_redundant_is_named(self):
        self.stack(migration("AddMine", [ADD], [DROP]))

        self.assertEqual(self.run_it(FakeEf(up=[], down=[])), 2)

        self.assertIn("EF no longer writes them", "\n".join(self.said))

    def test_the_new_migration_sorts_after_one_dated_in_the_future(self):
        self.stack(migration("AddMine", [ADD], [DROP]))

        self.assertEqual(self.run_it(FakeEf(stamp="20260101120000")), 0, "\n".join(self.said))

        self.assertIn("20260103000001_AddMine.cs", self.files())
        self.assertEqual(self.read(f"{APP.path}/20260103000001_AddMine.Designer.cs"),
                         '[Migration("20260103000001_AddMine")]\n')

    def test_a_failure_leaves_the_tree_as_it_was(self):
        self.stack(migration("AddMine", [ADD], [DROP]))

        with self.assertRaisesRegex(rm.Refusal, "the build failed"):
            self.run_it(FakeEf(fail=True))

        self.assertEqual(rm.Repo(self.root).lines("status", "--porcelain"), [])

    def test_a_failed_snapshot_check_leaves_the_tree_as_it_was(self):
        self.stack(migration("AddMine", [ADD], [DROP]))

        with self.assertRaisesRegex(rm.Refusal, "pending changes"):
            self.run_it(FakeEf(pending=True))

        self.assertEqual(rm.Repo(self.root).lines("status", "--porcelain"), [])

    def test_refuses_a_base_that_does_not_exist(self):
        with self.assertRaisesRegex(rm.Refusal, "no commit called nowhere"):
            self.run_it(FakeEf(), onto="nowhere")

    def test_openapi_counts_when_a_conflict_kept_the_bases_copy(self):
        self.git("checkout", "-q", "-b", "theirs")
        self.write(rm.OPENAPI, "theirs\n")
        self.commit("theirs")
        self.git("checkout", "-q", "-b", "mine", "master")
        self.write(rm.OPENAPI, "mine\n")
        self.commit("mine")
        self.git("merge", "-q", "--no-ff", "-X", "theirs", "theirs", "-m", "stack")

        self.assertTrue(rm.changes_openapi(rm.Repo(self.root), "theirs", "master"))

    def test_refuses_a_dirty_tree(self):
        self.stack(migration("AddMine", [ADD], [DROP]))
        self.write("notes.txt", "x")
        with self.assertRaisesRegex(rm.Refusal, "not clean"):
            self.run_it(FakeEf())

    def test_refuses_a_base_that_is_not_merged(self):
        self.git("checkout", "-q", "-b", "theirs")
        self.add_migration(THEIRS, "// theirs\n", "Theirs")
        self.commit("theirs")
        self.git("checkout", "-q", "-b", "mine", "master")
        with self.assertRaisesRegex(rm.Refusal, "merge theirs into this branch first"):
            self.run_it(FakeEf())

    def test_refuses_to_take_another_branchs_migration_for_its_own(self):
        self.stack(migration("AddMine", [ADD], [DROP]))
        with self.assertRaisesRegex(rm.Refusal, f"{THEIRS} came in from another branch"):
            self.run_it(FakeEf(), onto="master")

    def test_refuses_a_base_that_lacks_a_migration_of_master(self):
        self.git("checkout", "-q", "-b", "other")
        self.write("other.txt", "x")
        self.commit("other")
        self.stack(migration("AddMine", [ADD], [DROP]), theirs_in_master=True)
        with self.assertRaisesRegex(rm.Refusal, "merge master into other"):
            self.run_it(FakeEf(), onto="other")

    def test_never_touches_a_migration_already_in_master(self):
        self.stack(migration("AddMine", [ADD], [DROP]))
        self.git("checkout", "-q", "master")
        self.git("merge", "-q", "--no-ff", "mine", "-m", "merged")
        self.git("checkout", "-q", "mine")
        self.git("merge", "-q", "master")

        self.assertEqual(self.run_it(FakeEf(fail=True), onto="master"), 0)

        self.assertIn("Nothing to redo", self.said[0])

    def test_on_master_after_the_branch_ahead_has_merged(self):
        self.stack(migration("AddMine", [ADD], [DROP]), theirs_in_master=True)
        ef = FakeEf()

        self.assertEqual(self.run_it(ef, onto="master"), 0, "\n".join(self.said))

        self.assertEqual(ef.snapshot_given_to_add, "Base\nTheirs\n")
        self.assertIn(f"{THEIRS}.cs", self.files())

    def test_asks_before_redoing_a_migration_another_branch_also_holds(self):
        # A branch cut from another's: that one's migration is on this branch's first-parent line, like its own.
        self.git("checkout", "-q", "-b", "theirs")
        self.add_migration(THEIRS, "// theirs\n", "Theirs")
        self.commit("theirs")
        self.git("update-ref", "refs/remotes/origin/theirs", "HEAD")
        self.git("checkout", "-q", "-b", "mine")
        self.git("update-ref", "refs/remotes/origin/mine", "HEAD")

        with self.assertRaisesRegex(rm.Refusal, f"also on origin/theirs.*--mine {THEIRS}"):
            self.run_it(FakeEf(fail=True), onto="master")

        self.assertEqual(self.run_it(FakeEf(up=[], down=[]), onto="master", mine=frozenset({THEIRS})), 0)

    def test_a_branch_stacked_behind_is_not_another_owner(self):
        self.stack(migration("AddMine", [ADD], [DROP]))
        self.git("checkout", "-q", "-b", "behind", "master")
        self.write("behind.txt", "x")
        self.commit("behind")
        self.git("merge", "-q", "--no-ff", "mine", "-m", "stack on mine")
        self.git("update-ref", "refs/remotes/origin/behind", "HEAD")
        self.git("checkout", "-q", "mine")

        self.assertEqual(self.run_it(FakeEf()), 0, "\n".join(self.said))

    def test_the_command_line_passes_mine_on_and_unwinds_on_a_timeout(self):
        self.git("checkout", "-q", "-b", "theirs")
        self.add_migration(THEIRS, "// theirs\n", "Theirs")
        self.commit("theirs")
        self.git("update-ref", "refs/remotes/origin/theirs", "HEAD")
        self.git("checkout", "-q", "-b", "mine")
        self.addCleanup(signal.signal, signal.SIGTERM, signal.getsignal(signal.SIGTERM))
        argv = ["--onto", "master", "--master", "master", "--no-openapi"]
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(rm.main(argv, self.root, FakeEf(up=[], down=[])), 1)
            self.assertEqual(rm.main([*argv, "--mine", THEIRS], self.root, FakeEf(up=[], down=[])), 0)

        with self.assertRaises(SystemExit):
            signal.getsignal(signal.SIGTERM)(signal.SIGTERM, None)

    def test_this_branchs_own_remote_copy_is_not_another_branch(self):
        self.stack(migration("AddMine", [ADD], [DROP]))
        self.git("update-ref", "refs/remotes/origin/mine", "HEAD")

        self.assertEqual(self.run_it(FakeEf()), 0, "\n".join(self.said))

    def test_an_id_already_renamed_is_put_back_when_a_later_file_cannot_be_written(self):
        self.stack(migration("AddMine", [ADD], [DROP]))
        self.write("AAA.md", MINE + "\n")
        self.write("zzz.md", MINE + "\n")
        self.commit("docs")
        write = pathlib.Path.write_bytes

        def fail_on_the_last(path, data):
            if path.name == "zzz.md":
                raise PermissionError(path.name)
            return write(path, data)

        with mock.patch.object(pathlib.Path, "write_bytes", fail_on_the_last), self.assertRaises(PermissionError):
            self.run_it(FakeEf())

        self.assertEqual(rm.Repo(self.root).lines("status", "--porcelain"), [])

    def test_refuses_two_migrations_of_one_context(self):
        self.stack(migration("AddMine", [ADD], [DROP]))
        self.add_migration("20260105000000_AddMore", "// more\n")
        self.commit("more")
        with self.assertRaisesRegex(rm.Refusal, "one per context"):
            self.run_it(FakeEf())


class Statements(unittest.TestCase):
    def test_braces_and_semicolons_in_strings_and_comments_are_not_code(self):
        source = migration("X", ['migrationBuilder.Sql(@"a ""}"" ;");  // }; a comment', "if (x) { y(); } else { z(); }",
                                 "var c = '}';"], [])
        self.assertEqual(rm.statements(source, "Up"),
                         ['migrationBuilder.Sql(@"a ""}"" ;");', "if(x){y();}else{z();}", "var c='}';"])
        self.assertEqual(rm.statements(source, "Down"), [])

    def test_layout_and_comments_do_not_make_a_difference(self):
        old = migration("X", ['// why\n            migrationBuilder.DropColumn(name: "Mine", table: "T");'], [ADD])
        self.assertEqual(rm.compare(old, migration("X", [DROP], [ADD])), rm.Comparison([], [], []))

    def test_a_changed_argument_is_both_lacking_and_stale(self):
        found = rm.compare(migration("X", [ADD], []), migration("X", [ADD.replace("true", "false")], []))
        self.assertEqual((len(found.lacking), len(found.stale), found.by_hand), (1, 1, []))


if __name__ == "__main__":
    unittest.main()
