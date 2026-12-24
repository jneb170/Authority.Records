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


# The balanced strategy weighs a class by its listed test count times the first multiplier whose
# prefix matches (default 1). Test count is a poor stand-in for time where a class starts real
# PostgreSQL databases or builds a volume fixture, so those have rows. A multiplier is roughly the class's
# seconds a test over an ordinary test's (about 0.8 s on 4 cores). Measured 22 and 24 Dec 2026 with a trx logger,
# AUTHORITY_TEST_POSTGRES set; time the classes again if a shard climbs towards the job's timeout-minutes.
# Rows are for the classes that move the balance: the slow-to-start and the long-running ones.
# NIBRS submission on PostgreSQL turns parallel running off, so its minutes add to a shard's wall time on
# top of everything else there: its weight is four times its own time (one per thread it holds idle).
# The first matching prefix wins, so a class's own row stays above its namespace's.
WEIGHT_MULTIPLIERS: tuple[tuple[str, int], ...] = (
    ("Infrastructure.IntegrationTests.Postgres.PostgresNibrsSubmissionTests", 500),
    ("Infrastructure.IntegrationTests.Postgres.PostgresCourtOrderCarryOutTests", 60),
    ("Infrastructure.IntegrationTests.Postgres.PostgresFamilyViolenceTests", 24),
    ("Infrastructure.IntegrationTests.Postgres.PostgresStandardReportTests", 40),
    ("Infrastructure.IntegrationTests.Postgres.PostgresReportBuilderTests", 28),
    ("Infrastructure.IntegrationTests.Postgres.AgencyRolesAsDataTests", 21),
    ("Infrastructure.IntegrationTests.Postgres.RestrictedJuvenileGrantTests", 20),
    ("Infrastructure.IntegrationTests.Postgres.PostgresAuditIntegrityTests", 13),
    ("Infrastructure.IntegrationTests.Postgres.PostgresCourtOrderExecutorTests", 12),
    ("Infrastructure.IntegrationTests.Postgres.PostgresEvidenceHoldTests", 10),
    ("Infrastructure.IntegrationTests.Postgres.PostgresUserSettingTests", 9),
    ("Infrastructure.IntegrationTests.Postgres.PostgresRoleSettingTests", 10),
    ("Infrastructure.IntegrationTests.Postgres.RetiredVehicleRolesOffTests", 8),
    ("Infrastructure.IntegrationTests.Postgres.PostgresDatabaseStartupTests", 7),
    ("Infrastructure.IntegrationTests.Postgres.", 4),
    ("Infrastructure.IntegrationTests.Evidence.PostgresEvidenceInventoryTests", 12),
    ("Infrastructure.IntegrationTests.Evidence.PostgresEvidenceAppendOnlyTests", 10),
    ("Infrastructure.IntegrationTests.Evidence.PostgresEvidence", 7),
    ("Infrastructure.IntegrationTests.Search.SearchAllTests", 9),
    ("Infrastructure.IntegrationTests.Printing.PseudonymWithdrawalTests", 7),
    ("Infrastructure.IntegrationTests.Reports.StandardReportTests", 5),
    ("Infrastructure.IntegrationTests.Projections.ProjectionReplayTests", 5),
    ("Infrastructure.IntegrationTests.Calls.CallImportTests", 4),
    ("Infrastructure.IntegrationTests.MasterIndices.NameMatchingFlowTests", 4),
    ("Infrastructure.IntegrationTests.CourtOrderRegister.CourtOrderReIdentifyRestoreTests", 6),
    ("Infrastructure.IntegrationTests.CourtOrderRegister.CourtOrderReIdentifyCarryOutTests", 3),
    ("Infrastructure.IntegrationTests.Interfaces.OutboundDeliveryWorkerTests", 2),
    ("Infrastructure.IntegrationTests.Reports.PublicOutputTests", 3),
    ("Infrastructure.IntegrationTests.CourtOrderRegister.CourtOrderRestoreCheckTests", 3),
    ("Infrastructure.IntegrationTests.Evidence.EvidenceHoldFlowTests", 2),
    ("Infrastructure.IntegrationTests.Cases.CaseManagementFlowTests", 2),
    ("Infrastructure.IntegrationTests.Restrictions.RestrictedRecordSurfaceTests", 2),
    ("Infrastructure.IntegrationTests.Restrictions.JuvenileOnlyNameTests", 2),
)


def class_weight(cls: str, count: int) -> int:
    for prefix, multiplier in WEIGHT_MULTIPLIERS:
        if cls.startswith(prefix):
            return count * multiplier
    return count


def partition_classes(
    counts: dict[str, int], total: int, strategy: str
) -> list[list[str]]:
    """Partition discovered classes deterministically across `total` shards."""
    buckets: list[list[str]] = [[] for _ in range(total)]
    if strategy == "round-robin":
        for idx, cls in enumerate(sorted(counts)):
            buckets[idx % total].append(cls)
    elif strategy == "balanced":
        weights = [0] * total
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
