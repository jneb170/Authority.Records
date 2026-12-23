using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Nibrs;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// <see cref="NibrsSubmissionWorker"/> (roadmap 1.15, D18): it builds a submission asked for with no signed-in user, in
/// system mode, so restricted, juvenile and sealed records are carried (the file is complete or wrong); every read is
/// pinned to the submission's agency, so another agency's record never enters it; a submission found preparing after a
/// crash is built again from nothing; and a failure leaves a reason that names no record.
/// </summary>
public sealed class NibrsSubmissionWorkerTests : NibrsSubmissionHarness
{
    [Fact]
    public async Task The_worker_builds_with_no_user_and_carries_restricted_juvenile_and_sealed_records()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var plain = await RobberyAsync(At(Day(3)), "26-N0001");
        var sensitive = await RobberyAsync(At(Day(4)), "26-N0002");
        var internalOnly = await RobberyAsync(At(Day(5)), "26-N0003");
        ActWith(new HashSet<string>
        {
            Permissions.IncidentRead, Permissions.RecordRestrict, Permissions.RestrictedSensitive, Permissions.RestrictedInternal,
        });
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, sensitive, RestrictionCategories.Sensitive, "Informant."));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, internalOnly, RestrictionCategories.Internal, "Officer involved."));
        ActWith(null);
        var juvenile = await RobberyAsync(At(Day(6)), "26-N0004", offenderAge: "15");
        var sealedIncident = await RobberyAsync(At(Day(7)), "26-N0005");
        await using (var db = CreateDb())
        {
            // Sealed follows a court order (1.20); the flag is written here as that order would leave it.
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(sealedIncident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident,
                RecordRestrictions.Sealed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        // Under an order of nondisclosure, in an agency that keeps such records to a permission (3.3 D15, D24).
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly));
        var nondisclosed = await RobberyAsync(At(Day(8)), "26-N0006");
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, nondisclosed);

        // Each is restricted, so a context with no user outside system mode would not see it.
        await using (var db = CreateDb())
        {
            var flags = await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(r => r.RecordId, r => r.Flags);
            Assert.True(flags[sensitive].HasFlag(RecordRestrictions.Sensitive));
            Assert.True(flags[internalOnly].HasFlag(RecordRestrictions.Internal));
            Assert.True(flags[juvenile].HasFlag(RecordRestrictions.Juvenile));
            Assert.True(flags[sealedIncident].HasFlag(RecordRestrictions.Sealed));
        }

        var id = await RequestAsync();
        Assert.Equal(1, await RunWorkerAsync());

        var submission = await LoadAsync(id);
        Assert.Equal(NibrsSubmissionStatus.Prepared, submission.Status);
        Assert.Equal(UserA, submission.PreparedByUserId); // who asked; the build itself ran as no one
        foreach (var incident in new[] { plain, sensitive, internalOnly, juvenile, sealedIncident, nondisclosed })
        {
            var item = ItemOf(submission, incident);
            Assert.False(item.Held, item.HoldReasons);
            Assert.NotNull(item.FirstLine);
        }

        // Nothing is left preparing, so the next pass has nothing to do.
        Assert.Equal(0, await RunWorkerAsync());
    }

    [Fact]
    public async Task Another_agencys_records_never_enter_a_submission()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var person = await CreateNameAsync("Moreno", "Ana", new DateTime(1988, 4, 4));
        var ours = await RobberyAsync(At(Day(8)), "26-G0001");
        var ourArrest = await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(10, 0)), "AR-26-1001", person);

        // The other agency, in the same jurisdiction: its own robbery and its arrest of the same person on the same day.
        ActAs(UserB, AgencyB);
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), ori: "TX0000002");
        var theirs = await RobberyAsync(At(Day(8)), "26-G0002");
        var theirArrest = await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(11, 0)), "AR-26-2001", person);
        // Their reports the state accepted, one changed since and one voided: their replacement and their delete.
        var theirChanged = await RobberyAsync(At(Day(9)), "26-G0003");
        var theirVoided = await RobberyAsync(At(Day(10)), "26-G0004");
        await AcceptIncidentAsync(theirChanged);
        await AcceptIncidentAsync(theirVoided);
        await SetVictimAgeAsync(theirChanged, "41");
        await Send(new VoidIncidentCommand(theirVoided, "Entered twice."));
        var theirRequest = await RequestAsync(ori: "TX0000002", agencyId: AgencyB);
        ActAs(UserA, AgencyA);

        var ourRequest = await RequestAsync();
        Assert.Equal(2, await RunWorkerAsync());

        var ourSubmission = await LoadAsync(ourRequest);
        Assert.True(Carries(ourSubmission, ours));
        Assert.True(Carries(ourSubmission, ourArrest));
        Assert.False(Carries(ourSubmission, theirs));
        Assert.False(Carries(ourSubmission, theirArrest));
        Assert.False(Carries(ourSubmission, theirChanged));
        Assert.False(Carries(ourSubmission, theirVoided));
        Assert.DoesNotContain(ItemOf(ourSubmission, ourArrest).ContributingRecordList, r => r.Id == theirArrest);
        Assert.All(ourSubmission.Items, i => Assert.Equal(AgencyA, i.AgencyId));

        var theirSubmission = await LoadAsync(theirRequest);
        Assert.True(Carries(theirSubmission, theirs));
        Assert.True(Carries(theirSubmission, theirArrest));
        Assert.Equal(NibrsSubmissionAction.Replace, ItemOf(theirSubmission, theirChanged).Action);
        Assert.Equal(NibrsSubmissionAction.Delete, ItemOf(theirSubmission, theirVoided).Action);
        Assert.False(Carries(theirSubmission, ours));
        Assert.All(await FileLinesAsync(theirRequest), l => Assert.Equal("TX0000002", l.Substring(16, 9)));
    }

    [Fact]
    public async Task A_submission_found_preparing_after_a_crash_is_built_again_from_nothing()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(9)), "26-Q0001");
        var id = await RequestAsync();

        // A run that saved part of its work and stopped: an item that no longer belongs, the submission still preparing.
        await using (var db = CreateDb())
        {
            var submission = await db.NibrsSubmissions.SingleAsync(s => s.Id == id);
            submission.AddItem(new NibrsSubmissionEntry
            {
                Action = NibrsSubmissionAction.Report, SourceKind = NibrsReportSourceKind.Incident, SourceId = Guid.NewGuid(), SourceRecordNumber = 1,
                HoldReasons = ["Left by a run that stopped."],
            });
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, await RunWorkerAsync());

        var rebuilt = await LoadAsync(id);
        Assert.Equal(NibrsSubmissionStatus.Prepared, rebuilt.Status);
        var item = Assert.Single(rebuilt.Items);
        Assert.Equal(robbery, item.SourceId);
        Assert.False(item.Held, item.HoldReasons);
    }

    [Fact]
    public async Task A_refused_request_fails_with_its_reason_and_an_error_with_a_reason_that_names_no_record()
    {
        // No start month: the request can't be prepared, and says why.
        await Send(new Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration.SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, Ori));
        var unset = await RequestAsync();
        Assert.Equal(1, await RunWorkerAsync());
        var refused = await LoadAsync(unset);
        Assert.Equal(NibrsSubmissionStatus.Failed, refused.Status);
        Assert.Contains("NibrsSubmissionStartMonth", refused.FailureReason);
        Assert.Empty(refused.Items);
        await DiscardAsync(unset);

        // An error part way: the submission fails with the worker's words, never the record's. The row here holds a number
        // no PostgreSQL column could (over 50 characters), so the item can't be recorded.
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(10)), "26-Y0001");
        await AcceptIncidentAsync(robbery);
        await Send(new VoidIncidentCommand(robbery, "Entered twice."));
        await using (var db = CreateDb())
        {
            var row = await db.NibrsReportStates.SingleAsync(s => s.SourceId == robbery);
            db.Entry(row).Property(nameof(NibrsReportState.AcceptedNumber)).CurrentValue = "26-Y0001-" + new string('9', 50);
            await db.SaveChangesAsync();
        }

        var failing = await RequestAsync();
        Assert.Equal(1, await RunWorkerAsync());
        var failed = await LoadAsync(failing);
        Assert.Equal(NibrsSubmissionStatus.Failed, failed.Status);
        Assert.Equal(NibrsSubmissionWorker.FailedReason, failed.FailureReason);
        Assert.DoesNotContain("26-Y", failed.FailureReason);
        Assert.Empty(failed.Items);
    }
}
