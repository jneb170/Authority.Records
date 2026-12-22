"""Tests for scripts/test-affected.py: python3 -m unittest scripts/ci/test_test_affected.py."""

from __future__ import annotations

import importlib.util
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
_spec = importlib.util.spec_from_file_location("test_affected", ROOT / "scripts/test-affected.py")
ta = importlib.util.module_from_spec(_spec)
sys.modules[_spec.name] = ta  # its dataclasses look their own module up by name
_spec.loader.exec_module(ta)

AREAS = {"Incident", "Arrest", "Release", "Nibrs", "Audit", "Name", "Property", "Demo", "DriversLicenseScan"}

TESTS = {
    ta.API_TESTS: ["UnitTest1.cs"],
    ta.DOMAIN_TESTS: ["Entities/IncidentTests.cs", "Nibrs/NibrsPropertyCheckTests.cs", "Entities/NameTests.cs"],
    ta.APPLICATION_TESTS: ["Incidents/CloseIncidentTests.cs", "Nibrs/NibrsViewsTests.cs", "Audit/AuditBehaviorTests.cs",
                           "Names/DriversLicenseScan/AamvaBarcodeParserTests.cs"],
    ta.INTEGRATION_TESTS: ["Release/ReleaseCopyFlowTests.cs", "Release/ReleaseCopyFlowTests.Issue.cs",
                           "Nibrs/ArresteeFlowTests.cs", "Audit/AccessAuditFlowTests.cs", "Postgres/PostgresBehaviorTests.cs",
                           "MasterIndices/MasterIndexHarness.cs", "Cases/IncidentLifecycleFlowTests.cs",
                           "MasterIndices/PropertyIndexFlowTests.cs"],
    ta.UI_TESTS: ["Api/ReleaseApiTests.cs", "Api/AuditApiTests.cs", "Api/OpenApiSnapshotTests.cs", "Api/IncidentApiTests.cs",
                  "Api/NibrsApiTests.cs", "Api/ApiTestHost.cs", "Postgres/PostgresHostTests.cs", "Demo/DemoSeedTests.cs",
                  "Api/PropertyApiTests.cs"],
}


LEAK_HELPER = "Infrastructure.IntegrationTests/TestInfrastructure/IdentifierLeakAssert.cs"


class Repo(ta.Repository):
    """A test tree given as lists; a file holds the class it is named for unless it is listed here."""

    CLASSES = {
        "MasterIndexHarness.cs": [], "ApiTestHost.cs": [], "IdentifierLeakAssert.cs": [],
        "CaseTaskFlowTests.cs": ["CaseManagementFlowTests"],  # one part of a partial class named for another file
        "SoftDeleteRestoreProjectionTests.cs": ["ArrestSoftDeleteProjectionTests", "CitationSoftDeleteProjectionTests"],
    }

    def __init__(self):
        super().__init__(ROOT, test_files=TESTS, areas=AREAS, linked={LEAK_HELPER: [ta.DOMAIN_TESTS, ta.UI_TESTS]})

    def test_classes(self, relative_path: str) -> list[str]:
        path = pathlib.PurePosixPath(relative_path)
        return self.CLASSES.get(path.name, [ta.class_name(path)])

    def postgres_classes(self, project: str) -> list[str]:
        return ["NibrsSubmissionPersistenceTests"] if project == ta.INTEGRATION_TESTS else []

    def readers(self, relative_path: str) -> list[str]:
        return {"Documents/charges.tx.json": [ta.INTEGRATION_TESTS, "Modules.Records.UI"],
                "web/src/features/release/spanMergeCases.json": [ta.DOMAIN_TESTS]}.get(relative_path, [])


def plan(*paths, lines=None, status="M"):
    return ta.build_plan([(status, p) for p in paths], Repo(), lambda path: (lines or {}).get(path))


def filters(p):
    return {project: s.filter() for project, s in p.selections.items() if not s.empty}


class TestFilesTests(unittest.TestCase):
    def test_a_test_file_runs_its_own_class(self):
        p = plan("Infrastructure.IntegrationTests/Release/ReleaseCopyFlowTests.cs")
        self.assertEqual({ta.INTEGRATION_TESTS: "FullyQualifiedName~.ReleaseCopyFlowTests"}, filters(p))
        self.assertFalse(p.postgres)

    def test_a_partial_class_file_names_its_class_once(self):
        p = plan("Infrastructure.IntegrationTests/Release/ReleaseCopyFlowTests.cs",
                 "Infrastructure.IntegrationTests/Release/ReleaseCopyFlowTests.Issue.cs")
        self.assertEqual({ta.INTEGRATION_TESTS: "FullyQualifiedName~.ReleaseCopyFlowTests"}, filters(p))

    def test_a_helper_runs_its_whole_project(self):
        p = plan("Infrastructure.IntegrationTests/MasterIndices/MasterIndexHarness.cs",
                 "Infrastructure.IntegrationTests/Release/ReleaseCopyFlowTests.cs")
        self.assertEqual({ta.INTEGRATION_TESTS: None}, filters(p))
        self.assertTrue(p.selections[ta.INTEGRATION_TESTS].whole)

    def test_a_file_runs_the_classes_declared_in_it_not_the_one_its_name_suggests(self):
        p = plan("Infrastructure.IntegrationTests/Cases/CaseTaskFlowTests.cs",
                 "Infrastructure.IntegrationTests/Projections/SoftDeleteRestoreProjectionTests.cs")
        self.assertEqual({ta.INTEGRATION_TESTS: "FullyQualifiedName~.CaseManagementFlowTests"
                          "|FullyQualifiedName~.ArrestSoftDeleteProjectionTests|FullyQualifiedName~.CitationSoftDeleteProjectionTests"},
                         filters(p))

    def test_a_helper_another_project_compiles_as_a_link_runs_that_project_too(self):
        p = plan(LEAK_HELPER)
        self.assertEqual({ta.INTEGRATION_TESTS: None, ta.DOMAIN_TESTS: None, ta.UI_TESTS: None}, filters(p))
        self.assertTrue(all(s.whole for s in p.selections.values()))

    def test_a_deleted_test_file_runs_nothing(self):
        p = plan("Modules.Records.UI.Tests/Api/ReleaseApiTests.cs", status="D")
        self.assertEqual({}, filters(p))
        self.assertEqual(1, len(p.left_out))

    def test_a_test_projects_own_project_file_runs_that_project_only(self):
        p = plan("Modules.Records.UI.Tests/Modules.Records.UI.Tests.csproj")
        self.assertEqual({ta.UI_TESTS: None}, filters(p))
        self.assertFalse(p.full)

    def test_a_postgres_test_runs_with_postgresql(self):
        p = plan("Infrastructure.IntegrationTests/Postgres/PostgresBehaviorTests.cs")
        self.assertTrue(p.postgres)
        self.assertEqual("FullyQualifiedName~.PostgresBehaviorTests|FullyQualifiedName~.Postgres.|FullyQualifiedName~.NibrsSubmissionPersistenceTests|FullyQualifiedName~.Persistence.", filters(p)[ta.INTEGRATION_TESTS])
        self.assertEqual("FullyQualifiedName~.Postgres.", filters(p)[ta.UI_TESTS])


class SourceFilesTests(unittest.TestCase):
    def test_a_feature_folder_selects_its_area_in_every_project_that_builds_on_it(self):
        p = plan("Modules.Records.Application/Release/Requests/ReleaseRequestCommands.cs")
        self.assertEqual({ta.INTEGRATION_TESTS: "FullyQualifiedName~Release", ta.UI_TESTS: "FullyQualifiedName~Release",
                          ta.APPLICATION_TESTS: None, ta.API_TESTS: None}, filters(p))
        # The application's own tests have nothing filed under Release, so they run whole rather than not at all.
        self.assertTrue(p.selections[ta.APPLICATION_TESTS].whole)

    def test_the_deepest_folder_that_names_an_area_wins(self):
        p = plan("Modules.Records.Application/Incidents/Nibrs/Commands/IncidentOffenseCommands.cs")
        self.assertEqual("FullyQualifiedName~Nibrs", filters(p)[ta.APPLICATION_TESTS])
        self.assertEqual("FullyQualifiedName~Nibrs", filters(p)[ta.UI_TESTS])
        self.assertNotIn(ta.DOMAIN_TESTS, filters(p))  # the domain does not build on the application

    def test_a_project_without_the_deepest_area_falls_back_to_the_next(self):
        p = plan("Modules.Records.Application/Names/DriversLicenseScan/AamvaBarcodeParser.cs")
        self.assertEqual("FullyQualifiedName~DriversLicenseScan", filters(p)[ta.APPLICATION_TESTS])
        self.assertIsNone(filters(p)[ta.INTEGRATION_TESTS])  # nothing filed under either name there: whole

    def test_a_file_in_a_generic_folder_is_placed_by_its_name(self):
        p = plan("Modules.Records.Domain/DomainEvents/IncidentClosedEvent.cs",
                 "Shared.Infrastructure/Persistence/Configurations/ArrestConfiguration.cs")
        self.assertEqual("FullyQualifiedName~Incident", filters(p)[ta.DOMAIN_TESTS])
        self.assertEqual("FullyQualifiedName~Incident|FullyQualifiedName~Arrest|FullyQualifiedName~.Postgres.|FullyQualifiedName~.NibrsSubmissionPersistenceTests|FullyQualifiedName~.Persistence.",
                         filters(p)[ta.INTEGRATION_TESTS])
        self.assertIsNone(filters(p)[ta.UI_TESTS])  # nothing there is filed under Arrest: whole
        self.assertTrue(p.postgres)

    def test_a_name_that_holds_two_areas_runs_both_whatever_order_a_set_gives_them(self):
        areas = {"Evidence", "Location", "Incident", "Arrest"}
        self.assertEqual(["Evidence", "Location"], ta.areas_in("EvidenceStorageLocation", areas))
        self.assertEqual(["Incident", "Arrest"], ta.areas_in("IncidentArrestLink", areas))
        self.assertEqual([["Incident", "Arrest"]],
                         ta.area_groups(pathlib.PurePosixPath("Modules.Records.Domain/Entities/IncidentArrestLink.cs"), areas))
        p = plan("Modules.Records.Domain/Entities/IncidentArrestLink.cs")
        self.assertEqual("FullyQualifiedName~Incident|FullyQualifiedName~Arrest", filters(p)[ta.INTEGRATION_TESTS])

    def test_what_every_request_passes_through_is_never_narrowed_to_an_area_in_its_name(self):
        for path in ["Modules.Records.Application/Common/Behaviors/AuditBehavior.cs",
                     "Modules.Records.UI/Middleware/DemoRateLimitMiddleware.cs"]:
            self.assertTrue(all(s.whole for s in plan(path).selections.values()), path)
        self.assertEqual({ta.API_TESTS: None, ta.APPLICATION_TESTS: None, ta.INTEGRATION_TESTS: None, ta.UI_TESTS: None},
                         filters(plan("Modules.Records.Application/Common/Behaviors/AuditBehavior.cs")))

    def test_a_folder_named_as_a_plural_selects_the_singular(self):
        self.assertEqual("Incident", ta.singular("Incidents"))
        self.assertEqual("Case", ta.singular("Cases"))
        self.assertEqual("Property", ta.singular("PropertyItems"))
        self.assertEqual("Nibrs", ta.singular("Nibrs"))
        self.assertEqual("Postgres", ta.singular("Postgres"))

    def test_a_file_that_names_no_area_runs_every_project_that_builds_on_it(self):
        p = plan("Modules.Records.Application/Common/Behaviors/ValidationBehavior.cs")
        self.assertEqual({ta.API_TESTS: None, ta.APPLICATION_TESTS: None, ta.INTEGRATION_TESTS: None, ta.UI_TESTS: None}, filters(p))
        self.assertFalse(p.postgres)

    def test_a_data_file_of_a_source_project_runs_every_project_that_builds_on_it(self):
        for data in ["Modules.Records.Application/Picklists/Ncic/Data/EyeColor.tsv",
                     "Modules.Records.Application/Names/Nicknames/StandardNicknames.csv",
                     "Modules.Records.Application/appsettings.json"]:
            p = plan(data)
            self.assertEqual({ta.API_TESTS: None, ta.APPLICATION_TESTS: None, ta.INTEGRATION_TESTS: None, ta.UI_TESTS: None},
                             filters(p), data)
            self.assertEqual([], p.left_out)
        self.assertEqual({ta.UI_TESTS: None}, filters(plan("Modules.Records.UI/Demo/Mugshots/one.png")))

    def test_prose_in_a_source_project_runs_nothing(self):
        p = plan("Modules.Records.Application/Picklists/README.md")
        self.assertEqual({}, filters(p))
        self.assertEqual(1, len(p.left_out))

    def test_persistence_runs_the_postgres_folders_through_postgresql(self):
        p = plan("Shared.Infrastructure/Persistence/AppDbContext.cs")
        self.assertTrue(p.postgres)
        self.assertEqual({ta.API_TESTS: None, ta.INTEGRATION_TESTS: None, ta.UI_TESTS: None}, filters(p))
        runs = ta.commands(p, [])
        self.assertTrue(all(run[0] == "scripts/test-postgres.sh" for run in runs))

    def test_a_migration_is_persistence_and_runs_the_models_own_tests(self):
        p = plan("Shared.Infrastructure/Persistence/Migrations/Postgres/20261209_AddDrugSeizure.cs")
        self.assertTrue(p.postgres)
        chosen = filters(p)[ta.INTEGRATION_TESTS]
        for term in [".Persistence.", ".Postgres.", ".NibrsSubmissionPersistenceTests"]:
            self.assertIn(f"FullyQualifiedName~{term}", chosen)

    def test_a_source_project_file_runs_what_builds_on_it(self):
        p = plan("Shared.Infrastructure/Shared.Infrastructure.csproj")
        self.assertEqual({ta.API_TESTS: None, ta.INTEGRATION_TESTS: None, ta.UI_TESTS: None}, filters(p))

    def test_the_solution_runs_everything_with_postgresql(self):
        p = plan("Authority.Records.sln")
        self.assertTrue(p.full)
        self.assertEqual([["scripts/test-postgres.sh", "./Authority.Records.sln", "--no-build", "-c", "Release"]], ta.commands(p, []))


class RegistryTests(unittest.TestCase):
    REGISTRY = "Modules.Records.UI/Api/RecordsApi.cs"

    def test_a_registry_line_that_names_an_area_runs_that_area_and_the_openapi_snapshot(self):
        p = plan(self.REGISTRY, lines={self.REGISTRY: ["api.MapAuditApi();"]})
        self.assertEqual({ta.UI_TESTS: "FullyQualifiedName~Audit|FullyQualifiedName~OpenApi"}, filters(p))

    def test_a_registry_line_that_is_not_a_registration_runs_the_project_whole(self):
        # Each holds an area's name (Name, Audit, Incident) without being that area's registration.
        for line in ["services.AddScoped<ITenantProvider>();", "services.AddScoped<IUserNameLookup>(sp => IsApi(sp));",
                     "// MapAuditApi comes after the status routes", "var incidents = api.MapGroup(\"/incidents\");",
                     "api.MapHealthChecks();"]:
            p = plan(self.REGISTRY, lines={self.REGISTRY: ["api.MapAuditApi();", line]})
            self.assertEqual({ta.UI_TESTS: None}, filters(p), line)

    def test_a_registry_with_no_lines_read_runs_the_project_whole(self):
        self.assertEqual({ta.UI_TESTS: None}, filters(plan(self.REGISTRY)))


class OtherFilesTests(unittest.TestCase):
    def test_documents_and_workflows_run_no_dotnet_test(self):
        p = plan("Documents/rms-feature-roadmap.md", ".github/workflows/deploy.yml", "web/src/App.tsx", "CLAUDE.md")
        self.assertEqual({}, filters(p))
        self.assertEqual([], ta.commands(p, []))
        self.assertEqual(4, len(p.left_out))
        self.assertIn("web/ changed", ta.describe(p, []))

    def test_a_data_file_outside_the_projects_runs_the_projects_that_name_it(self):
        p = plan("Documents/charges.tx.json")
        self.assertEqual({ta.INTEGRATION_TESTS: None, ta.UI_TESTS: None}, filters(p))  # the tests, and what builds on the UI
        self.assertEqual([], p.left_out)
        self.assertEqual({ta.DOMAIN_TESTS: None}, filters(plan("web/src/features/release/spanMergeCases.json")))
        unread = plan("web/package.json")
        self.assertEqual(({}, ["web/package.json"]), (filters(unread), unread.left_out))

    def test_the_openapi_snapshot_runs_its_test(self):
        self.assertEqual({ta.UI_TESTS: "FullyQualifiedName~OpenApi"}, filters(plan("web/openapi/v1.json")))

    def test_a_script_runs_the_script_tests(self):
        p = plan("scripts/ci/master-skip.py")
        self.assertTrue(p.script_tests)
        self.assertEqual({}, filters(p))


class TreeWideTests(unittest.TestCase):
    def terms(self, *paths) -> dict[str, list[str]]:
        changed = [("M", p) for p in paths]
        built = ta.build_plan(changed, Repo(), lambda path: None)
        ta.add_tree_wide(built, Repo(), changed)
        return {project: s.terms for project, s in built.selections.items() if not s.empty}

    def test_a_code_change_runs_the_tree_wide_tests_beside_its_area(self):
        terms = self.terms("Modules.Records.Application/Incidents/CloseIncidentCommand.cs")
        self.assertIn(".OpenApiSnapshotTests", terms[ta.UI_TESTS])
        self.assertIn("Incident", terms[ta.UI_TESTS])

    def test_the_tree_wide_terms_do_not_count_toward_the_filter_limit(self):
        selection = ta.Selection(terms=[f".C{i}Tests" for i in range(ta.MAX_TERMS)] + [".Architecture."], fixed=1)
        self.assertIsNotNone(selection.filter())

    def test_a_workflow_runs_the_script_tests(self):
        self.assertTrue(plan(".github/workflows/a11y.yml").script_tests)

    def test_a_term_no_test_holds_is_left_out(self):
        # The listed tree has no Architecture folder: a filter of that alone would select nothing and fail the run.
        self.assertNotIn(".Architecture.", self.terms("Modules.Records.UI/Services/IncidentService.cs")[ta.UI_TESTS])

    def test_documents_run_none_and_a_browser_test_runs_the_password_scan(self):
        self.assertEqual({}, self.terms("CLAUDE.md", "web/src/App.tsx"))
        self.assertEqual({ta.INTEGRATION_TESTS: [".PasswordLiteralsTests"]}, self.terms("web/e2e/warrants.spec.ts"))

    def test_every_tree_wide_term_still_names_a_test_in_the_real_tree(self):
        real = ta.Repository(ROOT)
        for project, terms in ta.TREE_WIDE.items():
            for term in terms:
                self.assertTrue(real.holds(project, term.strip(".")), f"{project}: {term}")


class CommandTests(unittest.TestCase):
    def test_projects_run_quickest_first_with_their_filters_and_passed_arguments(self):
        p = plan("Modules.Records.UI.Tests/Api/ReleaseApiTests.cs", "Modules.Records.Domain.Tests/Entities/NameTests.cs")
        self.assertEqual([
            ["dotnet", "test", f"./{ta.DOMAIN_TESTS}/{ta.DOMAIN_TESTS}.csproj", "--no-build", "-c", "Release",
             "--filter", "FullyQualifiedName~.NameTests", "--logger", "trx"],
            ["dotnet", "test", f"./{ta.UI_TESTS}/{ta.UI_TESTS}.csproj", "--no-build", "-c", "Release",
             "--filter", "FullyQualifiedName~.ReleaseApiTests", "--logger", "trx"],
        ], ta.commands(p, ["--logger", "trx"]))

    def test_too_many_terms_run_the_project_whole(self):
        s = ta.Selection()
        for i in range(ta.MAX_TERMS + 1):
            s.add_term(f".Class{i}Tests")
        self.assertIsNone(s.filter())

    def test_the_test_projects_listed_here_are_the_solutions(self):
        solution = (ROOT / "Authority.Records.sln").read_text(encoding="utf-8")
        for project in ta.TEST_PROJECTS:
            self.assertIn(f'"{project}"', solution)
            self.assertTrue((ROOT / project / f"{project}.csproj").is_file(), project)
        on_disk = {p.parent.name for p in ROOT.glob("*/*.csproj") if "Microsoft.NET.Test.Sdk" in p.read_text(encoding="utf-8")}
        self.assertEqual(set(ta.TEST_PROJECTS), on_disk)


class RealTreeTests(unittest.TestCase):
    """Against the repository as it is: what the lists above cannot show."""

    @classmethod
    def setUpClass(cls):
        cls.repository = ta.Repository(ROOT)

    def test_a_part_of_a_partial_class_gives_the_classs_own_name(self):
        self.assertEqual(["CaseManagementFlowTests"],
                         self.repository.test_classes("Infrastructure.IntegrationTests/Cases/CaseTaskFlowTests.cs"))

    def test_an_attribute_built_on_fact_marks_a_test_file(self):
        self.assertIn("PostgresBehaviorTests",
                      self.repository.test_classes("Infrastructure.IntegrationTests/Postgres/PostgresBehaviorTests.cs"))

    def test_a_harness_holds_no_test_class(self):
        self.assertEqual([], self.repository.test_classes("Infrastructure.IntegrationTests/MasterIndices/MasterIndexHarness.cs"))
        self.assertEqual([], self.repository.test_classes("no/such/file.cs"))

    def test_every_file_with_a_test_in_it_gives_a_class_to_run(self):
        missing = [f"{project}/{name}" for project, names in self.repository._test_files.items() for name in names
                   if ta.TEST_ATTRIBUTE.search((ROOT / project / name).read_text(encoding="utf-8", errors="replace"))
                   and not self.repository.test_classes(f"{project}/{name}")]
        self.assertEqual([], missing)

    def test_the_linked_files_are_read_from_the_project_files(self):
        self.assertEqual({ta.DOMAIN_TESTS, ta.UI_TESTS}, set(self.repository.linked[LEAK_HELPER]))
        for target in self.repository.linked:
            self.assertTrue((ROOT / target).is_file(), target)

    def test_the_dependents_are_the_project_references_followed_through(self):
        def references(project):
            text = (ROOT / project / f"{project}.csproj").read_text(encoding="utf-8")
            return {pathlib.PureWindowsPath(r).stem for r in re.findall(r'<ProjectReference Include="([^"]+)"', text)}

        def closure(project):
            seen, queue = set(), [project]
            while queue:
                for reference in references(queue.pop()):
                    if reference not in seen:
                        seen.add(reference)
                        queue.append(reference)
            return seen

        built_on = {project: closure(project) for project in ta.TEST_PROJECTS}
        for source, dependents in ta.DEPENDENTS.items():
            self.assertEqual({p for p, sources in built_on.items() if source in sources}, set(dependents), source)
        self.assertEqual(set().union(*built_on.values()) - set(ta.TEST_PROJECTS), set(ta.DEPENDENTS))


class RealDataFileTests(unittest.TestCase):
    def test_the_texas_charge_seed_is_read_by_the_integration_tests_and_the_ui(self):
        readers = ta.Repository(ROOT).readers("Documents/charges.tx.json")
        self.assertIn(ta.INTEGRATION_TESTS, readers)
        self.assertIn("Modules.Records.UI", readers)

    def test_postgresql_tests_outside_a_postgres_folder_are_found(self):
        self.assertIn("NibrsSubmissionPersistenceTests", ta.Repository(ROOT).postgres_classes(ta.INTEGRATION_TESTS))
        self.assertNotIn("PostgresBehaviorTests", ta.Repository(ROOT).postgres_classes(ta.INTEGRATION_TESTS))


class GitTests(unittest.TestCase):
    """changed_files and changed_lines against a repository made for the test."""

    def setUp(self):
        self._directory = tempfile.TemporaryDirectory()
        self.addCleanup(self._directory.cleanup)
        self.root = pathlib.Path(self._directory.name)
        self._root_before = ta.ROOT
        ta.ROOT = self.root
        self.addCleanup(lambda: setattr(ta, "ROOT", self._root_before))
        self.git("init", "-q", "-b", "master")
        self.write("kept.cs", "one\n")
        self.write("gone.cs", "one\n")
        self.write("registry.cs", "api.MapNameApi();\n")
        self.commit("base")
        self.git("checkout", "-q", "-b", "work")
        self.write("kept.cs", "one\ntwo\n")
        self.write("registry.cs", "api.MapNameApi();\n\napi.MapAuditApi();\n")
        (self.root / "gone.cs").unlink()
        self.write("added.cs", "new\n")
        self.commit("work")

    def git(self, *args):
        env = {**os.environ, "GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@example.invalid",
               "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@example.invalid"}
        subprocess.run(["git", "-c", "commit.gpgsign=false", *args], cwd=self.root, env=env, check=True, capture_output=True)

    def write(self, name, text):
        (self.root / name).write_text(text, encoding="utf-8")

    def commit(self, message):
        self.git("add", "-A")
        self.git("commit", "-q", "-m", message)

    def test_the_branchs_commits_are_read_with_their_status(self):
        self.assertEqual([("A", "added.cs"), ("D", "gone.cs"), ("M", "kept.cs"), ("M", "registry.cs")],
                         ta.changed_files("master", None))
        self.assertEqual(ta.changed_files("master", None), ta.changed_files("master", "work"))

    def test_uncommitted_and_untracked_files_count_unless_a_head_is_named(self):
        self.write("kept.cs", "one\ntwo\nthree\n")
        self.write("untracked.cs", "x\n")
        self.write("base-only.cs", "x\n")
        self.git("add", "base-only.cs")
        names = [name for _, name in ta.changed_files("master", None)]
        self.assertIn("untracked.cs", names)
        self.assertIn("base-only.cs", names)
        self.assertNotIn("untracked.cs", [name for _, name in ta.changed_files("master", "work")])

    def test_a_change_on_the_base_since_the_branch_left_it_is_not_this_branchs(self):
        self.git("checkout", "-q", "master")
        self.write("elsewhere.cs", "x\n")
        self.commit("on master")
        self.git("checkout", "-q", "work")
        self.assertNotIn("elsewhere.cs", [name for _, name in ta.changed_files("master", None)])

    def plan_printed(self, *flags):
        printed, before = __import__("io").StringIO(), sys.stdout
        sys.stdout = printed
        try:
            code = ta.main(["--dry-run", "--base", "master", *flags])
        finally:
            sys.stdout = before
        return code, printed.getvalue()

    def test_the_postgres_flags_add_and_remove_the_postgresql_run(self):
        code, plain = self.plan_printed()
        self.assertEqual((0, False), (code, "test-postgres.sh" in plain))
        _, forced = self.plan_printed("--postgres")
        self.assertIn("scripts/test-postgres.sh ./Infrastructure.IntegrationTests", forced)
        self.assertIn("FullyQualifiedName~.Postgres.", forced)

        (self.root / "Shared.Infrastructure/Persistence").mkdir(parents=True)
        self.write("Shared.Infrastructure/Persistence/AppDbContext.cs", "x\n")
        _, persistence = self.plan_printed()
        self.assertIn("scripts/test-postgres.sh ./Infrastructure.IntegrationTests/Infrastructure.IntegrationTests.csproj --no-build", persistence)
        _, without = self.plan_printed("--no-postgres")
        self.assertNotIn("test-postgres.sh", without)
        self.assertIn("dotnet test ./Infrastructure.IntegrationTests/Infrastructure.IntegrationTests.csproj --no-build", without)

    def test_full_runs_the_solution_through_postgresql_and_passes_arguments_on(self):
        _, printed = self.plan_printed("--full", "--", "--logger", "trx")
        self.assertIn("$ scripts/test-postgres.sh ./Authority.Records.sln --no-build -c Release --logger trx", printed)

    def test_a_files_changed_lines_leave_out_blank_ones_and_headers(self):
        self.assertEqual(["api.MapAuditApi();"], ta.changed_lines("master", None, "registry.cs"))
        self.assertEqual(["api.MapAuditApi();"], ta.changed_lines("master", "work", "registry.cs"))


class RunTests(unittest.TestCase):
    def setUp(self):
        self._stdout = sys.stdout
        sys.stdout = open(os.devnull, "w")
        self.addCleanup(lambda: (sys.stdout.close(), setattr(sys, "stdout", self._stdout)))

    def test_a_filter_that_selected_nothing_is_reported_though_the_command_succeeded(self):
        said = f"print('{ta.NOTHING_MATCHED} `FullyQualifiedName~.Gone` in Tests.dll')"
        self.assertEqual((0, True), ta.run([sys.executable, "-c", said]))

    def test_an_ordinary_run_gives_its_exit_code(self):
        self.assertEqual((0, False), ta.run([sys.executable, "-c", "print('Passed!')"]))
        self.assertEqual((3, False), ta.run([sys.executable, "-c", "import sys; sys.exit(3)"]))


if __name__ == "__main__":
    unittest.main()
