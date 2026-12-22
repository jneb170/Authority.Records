"""Tests for scripts/check-cjis-evidence.py: python3 -m unittest scripts/ci/test_check_cjis_evidence.py."""

from __future__ import annotations

import importlib.util
import pathlib
import sys
import tempfile
import unittest

try:
    import yaml
except ImportError:  # the checker needs no YAML library; one test compares with it where there is one
    yaml = None

ROOT = pathlib.Path(__file__).resolve().parents[2]
_spec = importlib.util.spec_from_file_location("check_cjis_evidence", ROOT / "scripts/check-cjis-evidence.py")
cce = importlib.util.module_from_spec(_spec)
sys.modules[_spec.name] = cce
_spec.loader.exec_module(cce)

DIGEST = """# Digest

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| AC-3 | Enforce | P1 | Existing |
| 5.20, 5.20.1 | Mobile | Existing | Existing |

| Value | Meaning |
|---|---|
| Agency | not a control |
"""
SPEC_16 = """# 1.6

- [x] **PR 1: this specification**.
- [ ] **PR 8: the production shape**. 8a and 8b.

## Owner checklist

- [ ] **O12. The vendor's written documents**
- [x] **O15.** The agency's list
"""
SPEC_33 = "- [ ] **PR 4: Remove.**\n- [x] **PR 3a: one half**\n- [ ] **PR 3b: the other**\n"
TESTS_CS = """namespace X.Tests;

public sealed class GateTests
{
    [Fact]
    public async Task Refuses() { }

    [Theory]
    [InlineData("a",
        "b")]
    // why
    public void Refuses_each(string a, string b) { }

    [PostgresFact]
    public void On_postgres() { }

    [Fact(Skip = "later")]
    public void Not_now() { }

    public void Helper() { }

    private sealed class Nested
    {
        public void Inside() { }
    }

    [Fact]
    public void After_a_nested_class() { }
}

public sealed class OtherTests
{
    [Fact]
    public void Elsewhere() { }
}
"""
WEB_TEST = "it('covers the page, then \"asks\"', async () => {})\nit.skip('is not run', () => {})\n"
DOC = "# Runbook\n\n```bash\n## not a heading\n```\n\n## Back up\n"

AC3 = """  - id: "AC-3"
    title: Enforced
    cloud: both
    hands: [application]
    status: met
    evidence:
      - test: GateTests.Refuses
"""
MOBILE = """  - id: "5.20, 5.20.1"
    title: Mobile
    cloud: agency
    hands: [agency]
    status: duty
    evidence:
      - owner: O15
"""


class CheckCjisEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = pathlib.Path(self.tmp.name)
        self.write(cce.DIGEST, DIGEST)
        self.write(cce.SPEC, SPEC_16)
        self.write(cce.ROADMAP, "| 1G.1 | Queries | 1G |\n| 4.5 | Sign-on | 4 |\n")
        self.write("Documents/specs/3.3-sealing.md", SPEC_33)
        self.write("X.Tests/GateTests.cs", TESTS_CS)
        self.write("X/Gate.cs", "public class Gate { void Check() { } }\n")
        self.write("web/src/Lock.test.tsx", WEB_TEST)
        self.write("Documents/runbook.md", DOC)

    def write(self, rel: str, text: str) -> None:
        path = self.root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")

    def check(self, *entries: str) -> list[str]:
        self.write(cce.MATRIX, "# a comment\n\ncontrols:\n" + "\n".join(entries))
        return cce.check(cce.Tree(self.root))[1]

    def one(self, *entries: str) -> str:
        """The single problem the entries give."""
        errors = self.check(*entries)
        self.assertEqual(len(errors), 1, errors)
        return errors[0]

    @staticmethod
    def ac3(**fields: str) -> str:
        """AC-3 with the given lines in place of its own; the evidence is given as the lines under it."""
        base = {"title": "Enforced", "cloud": "both", "hands": "[application]", "status": "met", "evidence": "test: GateTests.Refuses"}
        out = ['  - id: "AC-3"']
        for key, value in {**base, **fields}.items():
            if key == "evidence":
                out += ["    evidence:"] + [f"      - {line}" for line in value.splitlines()] if value else []
            else:
                out.append(f"    {key}: {value}")
        return "\n".join(out) + "\n"

    def partly(self, **fields: str) -> str:
        return self.ac3(**{"status": "partly", "stops_at": "Half of it.", "closed_by": "[1.6 PR 8]", **fields})

    # ------------------------------------------------------------------------------------------------ the ids

    def test_a_correct_matrix_passes(self):
        self.assertEqual(self.check(AC3, MOBILE), [])

    def test_a_control_missing_from_the_matrix_is_reported(self):
        self.assertIn("5.20, 5.20.1: is in the digest and not in the matrix", self.one(AC3))

    def test_a_control_the_digest_does_not_have_is_reported(self):
        self.assertIn("AC-99: is not a control of the digest", self.one(AC3, MOBILE, AC3.replace("AC-3", "AC-99")))

    def test_a_control_given_twice_is_reported(self):
        self.assertIn("AC-3: is in the matrix twice", self.one(AC3, MOBILE, AC3))

    # ----------------------------------------------------------------------------------------------- pointers

    def test_a_test_that_is_in_no_test_file_is_reported(self):
        error = self.one(self.ac3(evidence="test: GateTests.Gone"), MOBILE)
        self.assertIn(f"{cce.MATRIX}:4: AC-3: test GateTests.Gone is in no test file", error)

    def test_a_test_belongs_to_the_class_that_declares_it(self):
        self.assertIn("is in no test file", self.one(self.ac3(evidence="test: GateTests.Elsewhere"), MOBILE))
        self.assertEqual(self.check(self.ac3(evidence="test: OtherTests.Elsewhere\ntest: GateTests.After_a_nested_class"), MOBILE), [])

    def test_a_theory_with_data_over_several_lines_and_a_postgres_fact_are_tests(self):
        self.assertEqual(self.check(self.ac3(evidence="test: GateTests.Refuses_each\ntest: GateTests.On_postgres"), MOBILE), [])

    def test_a_skipped_test_and_a_method_that_is_no_test_are_reported(self):
        self.assertIn("GateTests.Not_now is skipped", self.one(self.ac3(evidence="test: GateTests.Not_now"), MOBILE))
        self.assertIn("GateTests.Helper is not a test", self.one(self.ac3(evidence="test: GateTests.Helper"), MOBILE))

    def test_a_web_test_is_found_by_its_title_and_a_skipped_one_is_not(self):
        given = 'test: "web/src/Lock.test.tsx#covers the page, then \\"asks\\""'
        self.assertEqual(self.check(self.ac3(evidence=given), MOBILE), [])
        self.assertIn("test not found in web/src/Lock.test.tsx", self.one(self.ac3(evidence="test: web/src/Lock.test.tsx#is not run"), MOBILE))

    def test_a_dead_path_and_a_member_that_is_gone_are_reported(self):
        self.assertIn("AC-3: file not found: X/Gone.cs", self.one(self.ac3(evidence="code: X/Gone.cs"), MOBILE))
        self.assertIn("“Che” is not in X/Gate.cs", self.one(self.ac3(evidence="code: X/Gate.cs#Che"), MOBILE))
        self.assertEqual(self.check(self.ac3(evidence="code: X/Gate.cs#Check"), MOBILE), [])

    def test_a_path_is_given_in_full(self):
        self.assertIn("file not found: Gate.cs", self.one(self.ac3(evidence="code: Gate.cs"), MOBILE))

    def test_a_heading_that_does_not_exist_is_reported(self):
        self.assertEqual(self.check(self.partly(evidence="doc: Documents/runbook.md#Back up"), MOBILE), [])
        self.assertIn("no heading “Restore”", self.one(self.partly(evidence="doc: Documents/runbook.md#Restore"), MOBILE))
        self.assertIn("no heading “not a heading”", self.one(self.partly(evidence="doc: Documents/runbook.md#not a heading"), MOBILE))

    def test_an_owner_line_and_a_record_have_their_form(self):
        self.assertIn("O99 is not a line of the owner's checklist", self.one(AC3, MOBILE.replace("O15", "O99")))
        hosting = {"hands": "[hosting]"}
        self.assertEqual(self.check(self.ac3(evidence="record: 2026-12-22, restore drill, evidence bucket", **hosting), MOBILE), [])
        self.assertIn("a record is `YYYY-MM-DD", self.one(self.ac3(evidence="record: restore drill", **hosting), MOBILE))

    def test_infra_evidence_resolves_once_infra_exists(self):
        row = {"hands": "[hosting]", "evidence": "infra: infra/main.tf#aws_kms_key"}
        self.assertIn("before infra/ exists", self.one(self.ac3(**row), MOBILE))
        self.assertEqual(self.check(self.partly(**row), MOBILE), [])
        self.write("infra/main.tf", 'resource "aws_kms_key" "db" {}\n')
        self.assertEqual(self.check(self.ac3(**row), MOBILE), [])
        self.write("infra/main.tf", "\n")
        self.assertIn("“aws_kms_key” is not in infra/main.tf", self.one(self.partly(**row), MOBILE))

    # ----------------------------------------------------------------------------------- what a status may claim

    def test_met_without_evidence_is_reported(self):
        self.assertIn("AC-3: is met with no evidence", self.one(self.ac3(evidence=""), MOBILE))

    def test_met_by_the_application_on_a_document_alone_is_reported(self):
        self.assertIn("is met by the application without a test or code", self.one(self.ac3(evidence="doc: Documents/runbook.md#Back up"), MOBILE))

    def test_met_by_the_hosting_needs_a_resource_or_a_record(self):
        self.assertIn("is met by the hosting without", self.one(self.ac3(hands="[hosting]", evidence="code: X/Gate.cs"), MOBILE))
        self.assertIn("is met by the hosting without", self.one(self.ac3(hands="[application, hosting]"), MOBILE))

    def test_met_by_a_vendor_the_agency_or_the_csa_is_reported(self):
        for hand in ("vendor", "agency", "csa", "provider"):
            self.assertIn("cannot be met: only the application or the hosting", self.one(self.ac3(hands=f"[{hand}]"), MOBILE))

    def test_met_while_someone_else_answers_for_a_part_is_reported(self):
        self.assertIn("cannot be met with a part for the agency", self.one(self.ac3(hands="[application, agency]"), MOBILE))

    def test_partly_and_not_met_say_where_they_stop_and_what_closes_them(self):
        self.assertEqual(self.check(self.partly(), MOBILE), [])
        self.assertEqual(self.check(self.partly(status="not-met", evidence=""), MOBILE), [])
        errors = self.check(self.ac3(status="partly", evidence=""), MOBILE)
        self.assertEqual([e.split("AC-3: ")[1] for e in errors],
                         ["is partly without `stops_at`", "is partly without `closed_by`", "is partly met with no evidence of the part that is"])

    def test_a_duty_names_a_checklist_line_and_hides_no_software(self):
        self.assertIn("names no line of the owner's checklist", self.one(AC3, MOBILE.replace("owner: O15", "test: GateTests.Refuses")))
        self.assertIn("is a duty, so neither", self.one(AC3, MOBILE.replace("[agency]", "[agency, application]")))

    def test_a_row_no_software_answers_for_is_a_duty(self):
        self.assertIn("say `duty`", self.one(self.partly(hands="[vendor]"), MOBILE))

    def test_not_applicable_says_when_it_would_apply(self):
        self.assertIn("without `stops_at`", self.one(self.ac3(status="not-applicable", evidence=""), MOBILE))
        self.assertEqual(self.check(self.ac3(status="not-applicable", evidence="", stops_at="Applies once it is used."), MOBILE), [])

    def test_the_cloud_matrix_names_a_hand(self):
        self.assertIn("so `agency` is one of its hands", self.one(self.ac3(cloud="agency"), MOBILE))
        self.assertIn("so `csa` is one of its hands", self.one(self.ac3(cloud="cso"), MOBILE))

    # ------------------------------------------------------------------------------------------- what closes a row

    def test_what_closes_a_row_exists(self):
        for token in ("1.6 PR 8", "1.6 PR 8a", "1.20 PR 4", "1.20 PR 3b", "1G.1", '"4.5"', "O12", "unplanned"):
            self.assertEqual(self.check(self.partly(closed_by=f"[{token}]"), MOBILE), [], token)
        self.assertIn("1.6 PR 9 is not in the Progress list", self.one(self.partly(closed_by="[1.6 PR 9]"), MOBILE))
        self.assertIn("no single specification of 9.9", self.one(self.partly(closed_by="[9.9 PR 1]"), MOBILE))
        self.assertIn("soon is not", self.one(self.partly(closed_by="[soon]"), MOBILE))
        self.assertIn("O99 is not a line", self.one(self.partly(closed_by="[O99]"), MOBILE))

    def test_a_pull_request_that_is_ticked_no_longer_closes_a_row(self):
        self.assertIn("1.6 PR 1 is ticked in Documents/specs/1.6-", self.one(self.partly(closed_by="[1.6 PR 1]"), MOBILE))
        self.assertIn("1.20 PR 3a is ticked in Documents/specs/3.3-", self.one(self.partly(closed_by="[1.20 PR 3a]"), MOBILE))

    # -------------------------------------------------------------------------------------------- the digest's notes

    def test_a_note_to_verify_shows_on_a_row_it_names(self):
        self.write(cce.DIGEST, DIGEST + "\n<!-- VERIFY: 5.20.1 is garbled. -->\n<!-- VERIFY: the dates. -->\n")
        self.assertIn("5.20, 5.20.1: the digest's VERIFY note", self.one(AC3, MOBILE))
        self.assertEqual(self.check(AC3, MOBILE + "    verify: The text is garbled.\n"), [])

    # -------------------------------------------------------------------------------------------- reading the file

    def test_values_outside_the_lists_are_reported(self):
        self.assertIn("status `done` is not one of", self.one(self.ac3(status="done"), MOBILE))
        self.assertIn("hand `software` is not one of", self.one(self.ac3(hands="[software]"), MOBILE))
        self.assertIn("unknown field `note`", self.one(self.ac3(note="text"), MOBILE))
        self.assertIn("unknown evidence kind `link`", self.one(self.ac3(evidence="test: GateTests.Refuses\nlink: x"), MOBILE))
        self.assertIn("`title` is missing", self.one(AC3.replace("    title: Enforced\n", ""), MOBILE))

    def test_what_another_yaml_reader_would_read_differently_is_reported(self):
        for value in ("a: b", "a #b", "5.20", "yes", "'a'", "[a", "2026-12-22", '"a', "- a", "a "):
            self.assertIn("title: ", self.one(self.ac3(title=value), MOBILE).split("AC-3: ")[1], value)

    def test_a_line_outside_the_form_is_reported(self):
        self.assertIn(":6: AC-3: cannot read this line: more", self.one(AC3.replace("    cloud", "      more\n    cloud"), MOBILE))
        self.assertIn("`title` is given twice", self.one(AC3.replace("    cloud", "    title: Again\n    cloud"), MOBILE))

    def test_a_folded_block_is_one_line_of_text(self):
        rows, errors = cce.parse_matrix("controls:\n  - id: a\n    stops_at: >-\n      one: two\n      # three\n    title: b\n")
        self.assertEqual((errors, dict(rows[0])), ([], {"id": "a", "stops_at": "one: two # three", "title": "b"}))

    # ------------------------------------------------------------------------------------------------ the real files

    def test_the_repositorys_own_matrix_passes(self):
        rows, errors = cce.check(cce.Tree(ROOT))
        self.assertEqual(errors, [])
        self.assertGreater(len(rows), 300)

    @unittest.skipUnless(yaml, "PyYAML is not installed")
    def test_a_yaml_library_reads_the_real_matrix_the_same(self):
        text = (ROOT / cce.MATRIX).read_text(encoding="utf-8")
        library = [
            {key: [next(iter(p.items())) for p in value] if key == "evidence" else value for key, value in row.items()}
            for row in yaml.safe_load(text)["controls"]
        ]
        self.assertEqual([dict(row) for row in cce.parse_matrix(text)[0]], library)


if __name__ == "__main__":
    unittest.main()
