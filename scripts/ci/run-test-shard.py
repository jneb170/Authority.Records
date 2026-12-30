#!/usr/bin/env python3
"""Run one deterministic class-level shard of a .NET test assembly.

Discovers every test class in the compiled test assembly via `dotnet test --list-tests`,
partitions the classes deterministically across `total` shards (so the union of shards
1..total always equals 100% of discovered classes with zero omissions and zero cross-shard
fixture duplication), and runs `dotnet test <assembly> --filter ...` for the requested shard.

Usage:
    scripts/ci/run-test-shard.py <assembly.dll> <shard-1-based> <total-shards> [--strategy=round-robin|balanced] [--verify-only]
"""

from __future__ import annotations

import argparse
from collections import defaultdict
import os
import re
import subprocess
import sys

TEST_HEADER = "The following Tests are available:"
TEST_LINE_RE = re.compile(r"^    ([^\s()]+)\.([^\s().]+)(?:\(|$)")
VALID_CLASS_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_.+]*$")


def discover_classes(assembly: str) -> dict[str, int]:
    """Return {fully_qualified_class_name: discovered_test_count}."""
    env = {**os.environ, "DOTNET_CLI_UI_LANGUAGE": "en"}
    proc = subprocess.run(
        ["dotnet", "test", assembly, "--list-tests", "-v", "quiet"],
        capture_output=True,
        text=True,
        env=env,
        check=False,
    )
    if proc.returncode != 0:
        sys.stderr.write(proc.stdout)
        sys.stderr.write(proc.stderr)
        raise SystemExit(
            f"ERROR: `dotnet test --list-tests` failed for {assembly} (exit {proc.returncode})."
        )

    counts: dict[str, int] = defaultdict(int)
    in_list = False
    for line in proc.stdout.splitlines():
        if not in_list:
            if TEST_HEADER in line:
                in_list = True
            continue
        if not line.startswith("    "):
            continue
        match = TEST_LINE_RE.match(line)
        if not match:
            raise SystemExit(
                f"ERROR: Unrecognized test entry in `--list-tests` output for {assembly}: {line!r}"
            )
        cls = match.group(1)
        counts[cls] += 1

    if not in_list or not counts:
        sys.stderr.write(proc.stdout)
        sys.stderr.write(proc.stderr)
        raise SystemExit(f"ERROR: No tests discovered in {assembly}.")

    return dict(counts)


def validate_classes(classes: list[str]) -> None:
    """Reject class names that would break or collide under VSTest `FullyQualifiedName~Class.` filters."""
    for cls in classes:
        if not VALID_CLASS_RE.match(cls):
            raise SystemExit(
                f"ERROR: Class name {cls!r} is not a plain CLR identifier safe for VSTest filtering."
            )

    # VSTest's `~` operator is case-insensitive (OrdinalIgnoreCase). Verify no `<a.>` is a
    # substring of `<b.>` across all discovered classes. O(N^2) over ~100-200 classes takes <1 ms.
    with_dot = [(cls, (cls + ".").lower()) for cls in classes]
    for a, a_dot in with_dot:
        for b, b_dot in with_dot:
            if a != b and a_dot in b_dot:
                raise SystemExit(
                    f"ERROR: VSTest filter collision: {a + '.'!r} matches class {b!r}."
                )


# The balanced strategy weighs a class in seconds: its measured time below where it has one, else its listed
# test count times the seconds an ordinary test takes. Test count alone is a poor stand-in where a class starts
# real PostgreSQL databases or builds a volume fixture, so every class that took 40 seconds or more has a row
# (names without the assembly's namespace). Measured 25 Dec 2026 on 4 cores with a trx logger and
# AUTHORITY_TEST_POSTGRES set (a class's figure is the sum of its tests' durations). Measure all of them in one
# go when a shard climbs towards the job's timeout-minutes: only their sizes relative to each other matter.
# A class with a row keeps that weight however many tests it gains, until it is measured again.
NAMESPACE = "Infrastructure.IntegrationTests."
SECONDS_PER_TEST = 0.8
# For a PostgreSQL class with no row, a new one most of all: each starts databases of its own.
SECONDS_PER_POSTGRES_TEST = 3.3
# The one long class that turns parallel running off, so its time adds to its shard's wall time on top of everything else
# there, where nearly every other class runs four at a time: it weighs four times its own time.
SERIAL_CLASSES = {"Postgres.PostgresNibrsSubmissionTests": 4}
CLASS_SECONDS: dict[str, int] = {
    "Postgres.PostgresCourtOrderExecutorTests": 413,
    "Evidence.EvidenceHoldFlowTests": 394,
    "Release.ReleaseCopyFlowTests": 331,
    "Projections.ProjectionReplayTests": 323,
    "Postgres.PostgresNibrsSubmissionTests": 307,
    "Evidence.PostgresEvidenceInventoryTests": 277,
    "Postgres.PostgresCourtOrderReachTests": 224,  # measured by itself, 30 Dec 2026
    "Evidence.PostgresEvidenceAppendOnlyTests": 218,
    "Postgres.PostgresEvidenceHoldTests": 199,
    "Reports.StandardReportTests": 186,
    "MasterIndices.FieldContactLinkedRecordPseudonymTests": 181,
    "Cases.CaseManagementFlowTests": 178,
    "CourtOrderRegister.CourtOrderRestoreCheckTests": 144,
    "Reports.PublicOutputTests": 139,
    "CourtOrderRegister.CourtOrderReIdentifyCarryOutTests": 138,
    "Review.IncidentReviewFlowTests": 131,
    "Reports.ReportBuilderTests": 112,
    "CourtOrderRegister.CourtOrderObliterateTests": 112,
    "Postgres.PostgresGeofileTests": 110,
    "CourtOrderRegister.CourtOrderReIdentifyRestoreTests": 103,
    "Interfaces.OutboundDeliveryWorkerTests": 100,
    "Printing.PseudonymPrintTests": 100,
    "Postgres.PostgresInterfaceDeliveryTests": 95,
    "Postgres.PostgresDatabaseStartupTests": 92,
    "Restrictions.RestrictedRecordSurfaceTests": 91,
    "Postgres.PostgresUserSettingTests": 89,
    "Postgres.PostgresCourtOrderCarryOutTests": 88,
    "Search.SearchAllTests": 80,
    "CourtOrderRegister.CourtOrderRestoreTests": 79,  # measured by itself, 30 Dec 2026
    "Restrictions.JuvenileOnlyNameTests": 78,
    "CourtOrderRegister.CourtOrderExecutorRefusalTests": 76,
    "Postgres.DefaultRoleSetStepsTests": 73,
    "CourtOrderRegister.CourtOrderTextReviewTests": 71,
    "Restrictions.SealedRecordTests": 71,
    "MasterIndices.FieldContactDisposalTests": 70,
    "Postgres.RetiredVehicleRolesOffTests": 69,
    "Printing.ProtectedNameAuditLogTests": 68,
    "MasterIndices.VictimVehicleTests": 67,
    "Calls.CallImportTests": 66,
    "Organization.RestrictedScopeTests": 66,
    "CourtOrderRegister.CourtOrderReturnPackageContentTests": 66,
    "Evidence.EvidenceCustodyFlowTests": 63,
    "Reports.ReportFactsFlowTests": 63,
    "Postgres.PostgresDigitalEvidenceTests": 63,
    "Postgres.PostgresFieldContactDisposalTests": 63,
    "Cases.CaseFilingPseudonymTests": 62,
    "CourtOrderRegister.CourtOrderReIdentifyTests": 62,
    "Postgres.PostgresAuditIntegrityTests": 61,
    "Postgres.PostgresSuggestionTests": 60,
    "Interfaces.InterfaceMessageMonitorTests": 59,
    "CourtOrderRegister.CourtOrderObliterateRestoreTests": 58,
    "Interfaces.JailAnswersTests": 57,
    "Restrictions.OwnSealedRecordAuditLogTests": 56,
    "CourtOrderRegister.CourtOrderHiddenReportTests": 56,
    "Postgres.PostgresFamilyViolenceTests": 55,
    "Postgres.PostgresRoleSettingTests": 55,
    "Printing.PseudonymRecordTextTests": 52,
    "Suggestions.CallDraftTests": 51,
    "Postgres.PostgresNarrativeTemplateLayerTests": 51,
    "MasterIndices.FieldContactSearchTests": 51,
    "CourtOrderRegister.CourtOrderRestrictRestoreTests": 50,
    "CourtOrderRegister.CourtOrderReachTests": 48,  # measured by itself, 30 Dec 2026
    "Nibrs.NibrsSubmissionPreparationTests": 49,
    "MasterIndices.NameMatchingFlowTests": 48,
    "Postgres.PostgresFieldContactQueriesTests": 48,
    "Postgres.PostgresSearchAllTests": 47,
    "Arrests.ArrestCustodyFlowTests": 47,
    "Postgres.PostgresAddedFieldTests": 45,
    "Arrests.ArrestReviewPseudonymTests": 45,
    "Postgres.PostgresBehaviorTests": 44,
    "MasterIndices.ProtectionOrderFlowTests": 44,
    "MasterIndices.WarrantFlowTests": 43,
    "CourtOrderRegister.CourtOrderExecutorScenarioTests": 43,
    "Printing.RecordPrintFlowTests": 43,
    "Nibrs.NibrsSubmissionResponseTests": 43,
    "Evidence.PostgresEvidenceLocationConcurrencyTests": 42,
    "MasterIndices.FieldContactStopDataTests": 40,
    "Postgres.PostgresRegionPicklistTests": 40,
    "MasterIndices.FieldContactReadTests": 40,
}


# The UI tests have a table of their own, measured the same way (names without their namespace; every class of
# 20 seconds or more, 27 Dec 2026). Their durations leave out what a class does before its first test, starting a
# host of its own in about half of them, so every class also weighs a fixed cost. A class with no row is mostly
# quick theory cases, hence the small figure per test.
UI_NAMESPACE = "Modules.Records.UI.Tests."
UI_SECONDS_PER_CLASS = 20
UI_SECONDS_PER_TEST = 0.1
UI_CLASS_SECONDS: dict[str, int] = {
    "Demo.DemoSeederPasswordTests": 311,
    "Postgres.PostgresQuerySweepTests": 138,
    "Demo.DemoMapsTests": 80,
    "Api.ArrestApiTests": 74,
    "Api.NibrsApiTests": 72,
    "Api.CaseApiTests": 47,
    "Api.NibrsSubmissionApiTests": 47,
    "Health.ReadinessEndpointTests": 45,
    "Api.LockTakeoverApiTests": 43,
    "Api.CitationApiTests": 42,
    "Api.EvidenceDispositionApiTests": 42,
    "Api.MyWorkApiTests": 42,
    "Api.ClassicRedirectTests": 41,
    "Api.ActiveAgencyApiTests": 37,
    "Api.FieldContactApiTests": 37,
    "Api.RecordActionsApiTests": 37,
    "Api.ReleaseApiTests": 37,
    "Api.IncidentReviewApiTests": 36,
    "Api.RecordVersionApiTests": 36,
    "Api.NameProfileApiTests": 35,
    "Api.VehicleApiTests": 35,
    "Api.EvidenceItemApiTests": 33,
    "Api.OutputApiTests": 33,
    "Api.NameApiTests": 32,
    "Api.WarrantApiTests": 32,
    "Api.EvidenceHoldApiTests": 31,
    "Api.EvidenceInventoryApiTests": 31,
    "Api.ProtectionOrderApiTests": 30,
    "Api.MyLocksApiTests": 29,
    "Api.SupplementReviewApiTests": 29,
    "Api.AttachmentApiTests": 28,
    "Api.SuggestionApiTests": 28,
    "Demo.DemoCountyJailTests": 28,
    "Api.IncidentReopenRequestApiTests": 27,
    "Api.NarrativeApiTests": 27,
    "Api.RelationshipApiTests": 27,
    "Api.NameIndexApiTests": 26,
    "Api.PropertyApiTests": 26,
    "Api.FilingPacketBundleApiTests": 24,
    "Api.IncidentAmendmentApiTests": 24,
    "Api.ChargeAdminApiTests": 23,
    "Api.ReportBuilderApiTests": 23,
    "Api.ReportPersonApiTests": 23,
    "Api.RoleApiTests": 23,
    "Authorization.WithheldRecordPageTests": 23,
    "Api.ReportApiTests": 22,
    "Api.SearchInBodyApiTests": 22,
    "Api.Systems.SystemsMessageTests": 22,
    "Api.WorkNoticesApiTests": 22,
    "Authorization.RefusedRecordPageTests": 22,
    "Account.SessionLockTests": 21,
    "Api.AreaApiTests": 21,
    "Api.AuditSearchApiTests": 21,
    "Api.DigitalEvidenceApiTests": 21,
    "Api.IncidentApiTests": 21,
    "Api.IncidentLifecycleApiTests": 21,
    "Api.LocationApiTests": 21,
    "Api.MugshotApiTests": 21,
    "Api.AccessReadApiTests": 20,
    "Api.Systems.SystemsApiTests": 20,
    "Demo.DemoInterfacesTests": 20,
}


def class_weight(cls: str, count: int) -> float:
    if cls.startswith(UI_NAMESPACE):
        seconds = UI_CLASS_SECONDS.get(cls.removeprefix(UI_NAMESPACE), count * UI_SECONDS_PER_TEST)
        return seconds + UI_SECONDS_PER_CLASS
    name = cls.removeprefix(NAMESPACE)
    seconds = CLASS_SECONDS.get(name)
    if seconds is None:
        seconds = count * (SECONDS_PER_POSTGRES_TEST if ".Postgres" in cls else SECONDS_PER_TEST)
    return seconds * SERIAL_CLASSES.get(name, 1)


def partition_classes(
    counts: dict[str, int], total: int, strategy: str
) -> list[list[str]]:
    """Partition discovered classes deterministically across `total` shards."""
    buckets: list[list[str]] = [[] for _ in range(total)]
    if strategy == "round-robin":
        for idx, cls in enumerate(sorted(counts)):
            buckets[idx % total].append(cls)
    elif strategy == "balanced":
        weights = [0.0] * total
        weighted = {cls: class_weight(cls, cnt) for cls, cnt in counts.items()}
        for cls, weight in sorted(weighted.items(), key=lambda kv: (-kv[1], kv[0])):
            target = min(range(total), key=lambda i: (weights[i], i))
            buckets[target].append(cls)
            weights[target] += weight
        for bucket in buckets:
            bucket.sort()
    else:
        raise SystemExit(f"ERROR: Unknown strategy: {strategy!r}")

    # Invariant: disjoint, complete cover of all discovered classes.
    flat = [cls for bucket in buckets for cls in bucket]
    if len(flat) != len(counts) or set(flat) != set(counts):
        raise SystemExit("ERROR: Internal partition invariant failed.")
    return buckets


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("assembly", help="Path to compiled test assembly (.dll)")
    parser.add_argument("shard", type=int, help="1-based shard index")
    parser.add_argument("total", type=int, help="Total number of shards")
    parser.add_argument(
        "--strategy",
        choices=("round-robin", "balanced"),
        default="round-robin",
        help="Class assignment strategy (default: round-robin)",
    )
    parser.add_argument(
        "--verify-only",
        action="store_true",
        help="Discover, validate, and print shard partition summary without running tests",
    )
    args = parser.parse_args()

    if not os.path.isfile(args.assembly):
        print(f"ERROR: Test assembly not found: {args.assembly}", file=sys.stderr)
        return 2
    if args.total < 1 or not (1 <= args.shard <= args.total):
        print(
            f"ERROR: Invalid shard {args.shard}/{args.total} (expected 1 <= shard <= total).",
            file=sys.stderr,
        )
        return 2

    counts = discover_classes(args.assembly)
    all_classes = sorted(counts)
    validate_classes(all_classes)
    buckets = partition_classes(counts, args.total, args.strategy)

    total_listed = sum(counts.values())
    if args.verify_only:
        print(
            f"Verified {args.assembly}: {len(all_classes)} classes, {total_listed} listed tests "
            f"({args.total} {args.strategy} shards)"
        )
        for i, bucket in enumerate(buckets, start=1):
            listed = sum(counts[c] for c in bucket)
            print(f"  shard {i}/{args.total}: {len(bucket)} classes, {listed} listed tests")
        return 0

    selected = buckets[args.shard - 1]
    selected_listed = sum(counts[c] for c in selected)
    print(
        f"Running shard {args.shard}/{args.total} ({args.strategy}) of {args.assembly}: "
        f"{len(selected)}/{len(all_classes)} classes ({selected_listed}/{total_listed} listed tests)",
        flush=True,
    )

    if not selected:
        print("No classes assigned to this shard; nothing to run.", flush=True)
        return 0

    test_filter = "|".join(f"FullyQualifiedName~{cls}." for cls in selected)
    proc = subprocess.run(
        [
            "dotnet",
            "test",
            args.assembly,
            "--filter",
            test_filter,
            "--",
            "RunConfiguration.TreatNoTestsAsError=true",
        ],
        check=False,
    )
    return proc.returncode


if __name__ == "__main__":
    raise SystemExit(main())
