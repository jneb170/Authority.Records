"""Tests for scripts/test-affected.py: python3 -m unittest scripts/ci/test_test_affected.py."""

from __future__ import annotations

import importlib.util
import pathlib
import sys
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


class Repo(ta.Repository):
    """A test tree given as lists; a file is a test class unless it is named as a helper."""

    HELPERS = {"MasterIndexHarness.cs", "ApiTestHost.cs"}

    def __init__(self):
        super().__init__(ROOT, test_files=TESTS, areas=AREAS)

    def is_test_class(self, relative_path: str) -> bool:
        return pathlib.PurePosixPath(relative_path).name not in self.HELPERS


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
        self.assertEqual("FullyQualifiedName~.PostgresBehaviorTests|FullyQualifiedName~.Postgres.", filters(p)[ta.INTEGRATION_TESTS])
        self.assertEqual("FullyQualifiedName~.Postgres.", filters(p)[ta.UI_TESTS])


class SourceFilesTests(unittest.TestCase):
    def test_a_feature_folder_selects_its_area_in_every_project_that_builds_on_it(self):
        p = plan("Modules.Records.Application/Release/Requests/ReleaseRequestCommands.cs")
        self.assertEqual({ta.INTEGRATION_TESTS: "FullyQualifiedName~Release", ta.UI_TESTS: "FullyQualifiedName~Release",
                          ta.APPLICATION_TESTS: None}, filters(p))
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
        self.assertEqual("FullyQualifiedName~Incident|FullyQualifiedName~Arrest|FullyQualifiedName~.Postgres.",
                         filters(p)[ta.INTEGRATION_TESTS])
        self.assertTrue(p.postgres)

    def test_a_folder_named_as_a_plural_selects_the_singular(self):
        self.assertEqual("Incident", ta.singular("Incidents"))
        self.assertEqual("Case", ta.singular("Cases"))
        self.assertEqual("Property", ta.singular("PropertyItems"))
        self.assertEqual("Nibrs", ta.singular("Nibrs"))
        self.assertEqual("Postgres", ta.singular("Postgres"))

    def test_a_file_that_names_no_area_runs_every_project_that_builds_on_it(self):
        p = plan("Modules.Records.Application/Common/Behaviors/ValidationBehavior.cs")
        self.assertEqual({ta.APPLICATION_TESTS: None, ta.INTEGRATION_TESTS: None, ta.UI_TESTS: None}, filters(p))
        self.assertFalse(p.postgres)

    def test_persistence_runs_the_postgres_folders_through_postgresql(self):
        p = plan("Shared.Infrastructure/Persistence/AppDbContext.cs")
        self.assertTrue(p.postgres)
        self.assertEqual({ta.INTEGRATION_TESTS: None, ta.UI_TESTS: None}, filters(p))
        runs = ta.commands(p, [])
        self.assertTrue(all(run[0] == "scripts/test-postgres.sh" for run in runs))

    def test_a_migration_is_persistence(self):
        p = plan("Shared.Infrastructure/Persistence/Migrations/Postgres/20261209_AddDrugSeizure.cs")
        self.assertTrue(p.postgres)

    def test_a_source_project_file_runs_what_builds_on_it(self):
        p = plan("Shared.Infrastructure/Shared.Infrastructure.csproj")
        self.assertEqual({ta.INTEGRATION_TESTS: None, ta.UI_TESTS: None}, filters(p))

    def test_the_solution_runs_everything_with_postgresql(self):
        p = plan("Authority.Records.sln")
        self.assertTrue(p.full)
        self.assertEqual([["scripts/test-postgres.sh", "./Authority.Records.sln", "--no-build", "-c", "Release"]], ta.commands(p, []))


class RegistryTests(unittest.TestCase):
    REGISTRY = "Modules.Records.UI/Api/RecordsApi.cs"

    def test_a_registry_line_that_names_an_area_runs_that_area_and_the_openapi_snapshot(self):
        p = plan(self.REGISTRY, lines={self.REGISTRY: ["api.MapAuditApi();"]})
        self.assertEqual({ta.UI_TESTS: "FullyQualifiedName~Audit|FullyQualifiedName~OpenApi"}, filters(p))

    def test_a_registry_line_that_names_no_area_runs_the_project_whole(self):
        p = plan(self.REGISTRY, lines={self.REGISTRY: ["api.MapAuditApi();", "services.AddScoped<ITenantProvider>();"]})
        self.assertEqual({ta.UI_TESTS: None}, filters(p))

    def test_a_registry_with_no_lines_read_runs_the_project_whole(self):
        self.assertEqual({ta.UI_TESTS: None}, filters(plan(self.REGISTRY)))


class OtherFilesTests(unittest.TestCase):
    def test_documents_and_workflows_run_no_dotnet_test(self):
        p = plan("Documents/rms-feature-roadmap.md", ".github/workflows/deploy.yml", "web/src/App.tsx", "CLAUDE.md")
        self.assertEqual({}, filters(p))
        self.assertEqual([], ta.commands(p, []))
        self.assertEqual(4, len(p.left_out))
        self.assertIn("web/ changed", ta.describe(p, []))

    def test_the_openapi_snapshot_runs_its_test(self):
        self.assertEqual({ta.UI_TESTS: "FullyQualifiedName~OpenApi"}, filters(plan("web/openapi/v1.json")))

    def test_a_script_runs_the_script_tests(self):
        p = plan("scripts/ci/master-skip.py")
        self.assertTrue(p.script_tests)
        self.assertEqual({}, filters(p))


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


if __name__ == "__main__":
    unittest.main()
