using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Lookups;

namespace Infrastructure.IntegrationTests.Lookups;

/// <summary>The operator records (roadmap 1G.1 PR 18a, D6, D7), what the lookup form is told before anything is asked, and the device name (D8).</summary>
public sealed class LookupOperatorFlowTests : LookupHarness
{
    private static LookupOperatorInput Input(string? id = "tx-c300", DateOnly? certified = null, DateOnly? trained = null) =>
        new(id, LookupAccessLevel.InquiryOnly, false, certified ?? new DateOnly(2027, 6, 30), trained ?? new DateOnly(2026, 6, 1));

    private void ActAsKeeper(Guid? user = null)
    {
        ActAs(user ?? UserB, AgencyA);
        ActWith(new HashSet<string> { Permissions.LookupOperators });
    }

    [Fact]
    public async Task A_record_is_kept_with_its_history_and_the_audit_trail_names_the_record_and_not_the_ID()
    {
        ActAsKeeper();
        UserNames[UserC] = "Ana Rivera";
        var id = await Send(new RecordLookupOperatorCommand(UserC, Input()));
        var recorded = Assert.Single(await Send(new GetLookupOperatorsQuery()));
        Assert.Equal((id, "Ana Rivera", "TX-C300", "Inquiry only", LookupRefusal.None, false),
            (recorded.Id, recorded.Name, recorded.StateUserId, recorded.AccessLevelLabel, recorded.Refusal, recorded.RunsOutSoon));
        Assert.Equal(new DateOnly(2027, 6, 1), recorded.TrainingCoversThrough);

        Time.Advance(TimeSpan.FromSeconds(1));
        var version = await Send(new ChangeLookupOperatorCommand(id, Input("TX-C301", certified: new DateOnly(2026, 12, 31)), recorded.Version));
        var changed = Assert.Single(await Send(new GetLookupOperatorsQuery()));
        Assert.Equal((version, "TX-C301", true), (changed.Version, changed.StateUserId, changed.RunsOutSoon));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new ChangeLookupOperatorCommand(id, Input(), recorded.Version)));

        Time.Advance(TimeSpan.FromSeconds(1));
        await Send(new EndLookupOperatorCommand(id, version));
        Assert.Empty(await Send(new GetLookupOperatorsQuery()));
        Assert.Equal(LookupRefusal.NotAnOperator, Assert.Single(await Send(new GetLookupOperatorsQuery(IncludeEnded: true))).Refusal);

        var history = await Send(new GetLookupOperatorHistoryQuery(id));
        Assert.Equal(3, history.Count);
        Assert.StartsWith("Ended.", history[0].Summary, StringComparison.Ordinal);
        Assert.Contains("TX-C301", history[1].Summary, StringComparison.Ordinal);
        var rows = await AuditRowsAsync(id);
        Assert.Contains(rows, r => r.RecordType == AuditSubjects.LookupOperator);
        Assert.All(rows, r => Assert.DoesNotContain("TX-C30", r.Payload + r.Message, StringComparison.OrdinalIgnoreCase));
        await using var db = CreateDb();
        Assert.All(await db.AuditLogReadModels.IgnoreQueryFilters().ToListAsync(), r => Assert.DoesNotContain("tx-c30", r.Payload, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Nobody_records_or_changes_their_own_and_ending_it_only_takes_away()
    {
        var own = await OperatorAsync(UserB, "TX-B200");
        ActAsKeeper();
        await Assert.ThrowsAsync<DomainException>(() => Send(new ChangeLookupOperatorCommand(own, Input("TX-B201"), 1)));
        await Send(new EndLookupOperatorCommand(own, Assert.Single(await Send(new GetLookupOperatorsQuery())).Version));
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new RecordLookupOperatorCommand(UserB, Input())));
        Assert.Contains("yourself", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task One_person_has_one_record_and_one_ID_is_one_persons()
    {
        ActAsKeeper();
        var first = await Send(new RecordLookupOperatorCommand(UserC, Input()));
        Assert.Equal("lookup.operator.exists", (await Assert.ThrowsAsync<DomainException>(() => Send(new RecordLookupOperatorCommand(UserC, Input("TX-C9"))))).Code);
        Assert.Equal("lookup.operator.id-taken", (await Assert.ThrowsAsync<DomainException>(() => Send(new RecordLookupOperatorCommand(UserA, Input(" TX-C300 "))))).Code);

        // Two at once are held by the database.
        await using (var db = CreateDb())
        {
            db.LookupOperators.Add(LookupOperator.Record(JurisdictionId, AgencyA, UserA,
                new LookupOperatorDetails("TX-C300", LookupAccessLevel.InquiryOnly, false, new DateOnly(2027, 1, 1), new DateOnly(2026, 6, 1)), DateOnly.FromDateTime(Now), UserB, Now));
            var race = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
            Assert.Contains("state-issued ID", race.Message, StringComparison.Ordinal);
        }

        // An ended record frees both.
        await Send(new EndLookupOperatorCommand(first, Assert.Single(await Send(new GetLookupOperatorsQuery())).Version));
        await Send(new RecordLookupOperatorCommand(UserA, Input()));
        await Send(new RecordLookupOperatorCommand(UserC, Input("TX-C9")));
    }

    [Fact]
    public async Task What_is_no_ID_no_date_or_no_colleague_is_refused_and_another_agencys_record_is_none()
    {
        ActAsKeeper();
        var empty = await Assert.ThrowsAsync<ValidationException>(() => Send(new RecordLookupOperatorCommand(Guid.Empty, new LookupOperatorInput(" ", null, false, null, null))));
        Assert.Equal(5, empty.Errors.Select(e => e.PropertyName).Distinct().Count());
        await Assert.ThrowsAsync<DomainException>(() => Send(new RecordLookupOperatorCommand(UserC, Input(trained: new DateOnly(2026, 12, 23)))));
        Assert.Equal("lookup.operator.user", (await Assert.ThrowsAsync<DomainException>(() => Send(new RecordLookupOperatorCommand(Guid.NewGuid(), Input())))).Code);

        var id = await Send(new RecordLookupOperatorCommand(UserC, Input()));
        ActAs(UserB, AgencyB);
        Assert.Empty(await Send(new GetLookupOperatorsQuery(IncludeEnded: true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetLookupOperatorHistoryQuery(id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new EndLookupOperatorCommand(id, 1)));
    }

    [Fact]
    public async Task The_form_is_told_whether_the_agency_is_connected_and_what_ones_own_record_says()
    {
        var before = await Send(new GetLookupSetupQuery());
        Assert.True(before is { Connected: false, Simulated: false, ReasonRequired: true, WaitSeconds: 60, AnswerMinutes: 15, Operator: null, Refusal: LookupRefusal.NotAnOperator });

        await SetUpAsync();
        var ready = await Send(new GetLookupSetupQuery());
        Assert.True(ready is { Connected: true, Simulated: true, Refusal: LookupRefusal.None, RunsOutSoon: false });
        Assert.Equal(("TCIC", "TX-A100", new DateOnly(2027, 6, 1)), (ready.StateFileName, ready.Operator!.StateUserId, ready.Operator.TrainingCoversThrough));

        // Somebody who only keeps the records is told nothing of it.
        ActAsKeeper();
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetLookupSetupQuery()));
    }

    [Fact]
    public async Task The_device_name_is_the_connections_and_goes_with_the_next_ask()
    {
        var connection = await SetUpAsync();
        ActAs(UserB, AgencyA);
        ActWith(new HashSet<string> { Permissions.InterfaceConfigure });
        await using (var db = CreateDb())
        {
            var version = (await db.InterfaceConnections.SingleAsync()).Version;
            await Send(new NameInterfaceDeviceCommand(connection.Id, " ar.test-02 ", version));
            await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new NameInterfaceDeviceCommand(connection.Id, "AR.TEST-03", version)));
        }
        ActAs(UserA, AgencyA);
        ActInRole(RoleNames.Officer);
        await RunAsync();
        Assert.Equal("AR.TEST-02", Assert.Single(Switch.Asked).DeviceName);
    }
}
