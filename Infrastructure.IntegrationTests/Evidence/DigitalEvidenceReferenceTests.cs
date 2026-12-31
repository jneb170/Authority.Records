using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Evidence.DigitalEvidence;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using ValidationException = FluentValidation.ValidationException;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Digital evidence references (roadmap 1.11 PR 8, D22) through the real pipeline and query filters on SQLite: which incidents take
/// one, by status, review and scope; the same recording named twice; what a withdrawal keeps and shows; that another agency's
/// incident, a restricted one and a reference of another incident all read as not found; what an id or a reason that names a victim
/// with a pseudonym shows; and that no change row holds an id, a hash or a reason. Two adds at the same moment are
/// <c>PostgresDigitalEvidenceTests</c>'s; permissions and antiforgery over HTTP are <c>DigitalEvidenceApiTests</c>'s.
/// </summary>
public sealed class DigitalEvidenceReferenceTests : MasterIndexHarness
{
    private const string Hash = "9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08";
    private static readonly DateTime Captured = new(2026, 11, 20, 3, 15, 0, DateTimeKind.Utc);

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> WithoutPseudonyms = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public DigitalEvidenceReferenceTests()
    {
        UserNames[UserA] = "Officer Quill";
        UserNames[UserB] = "Sgt. Price";
    }

    private async Task<Guid> ReportAsync()
    {
        await Send(new SeedEvidenceDefaultsCommand()); // the two picklists; nothing the second time
        return await CreateIncidentAsync();
    }

    private Task<Guid> AddAsync(Guid incidentId, string externalId = "AX-2026-0001", string system = "BodyWornCamera", string category = "Arrest",
        DateTime? capturedAt = null, string? sha256 = null) =>
        Send(new AddDigitalEvidenceReferenceCommand(incidentId, system, externalId, category, capturedAt ?? Captured, sha256));

    private Task WithdrawAsync(Guid incidentId, Guid referenceId, string reason = "Wrong incident number typed.") =>
        Send(new WithdrawDigitalEvidenceReferenceCommand(incidentId, referenceId, reason));

    private Task<IReadOnlyList<DigitalEvidenceReferenceDto>> ReadAsync(Guid incidentId, bool includeWithdrawn = false) =>
        Send(new GetDigitalEvidenceReferencesQuery(incidentId, includeWithdrawn));

    private static async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    private readonly CapturingAuditWriter _audit = new();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private static async Task RefusedWithAsync(Func<Task> act, string what = "Incident record not found.") =>
        Assert.Equal(what, (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message);

    /// <summary>Puts the report in a status past the review freeze, as its own commands would.</summary>
    private async Task SetAsync(Guid incidentId, RecordStatus status)
    {
        await using var db = CreateDb();
        await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, status));
    }

    private async Task SetReviewAsync(Guid incidentId, string review)
    {
        await using var db = CreateDb();
        await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(u => u.SetProperty(i => i.ReviewStatus, review));
    }

    [Fact]
    public async Task A_reference_is_read_with_who_named_it_in_the_order_it_was_captured()
    {
        var incident = await ReportAsync();
        var later = await AddAsync(incident, "AX-2", capturedAt: Captured.AddHours(1));
        ActAs(UserB, AgencyA);
        var first = await AddAsync(incident, "  AX-1 ", category: "Pursuit", sha256: Hash);

        var read = await ReadAsync(incident);

        Assert.Equal([first, later], read.Select(r => r.Id));
        Assert.Equal(("BodyWornCamera", "AX-1", false, "Pursuit"), (read[0].SystemCode, read[0].ExternalId, read[0].ExternalIdWithheld, read[0].CategoryCode));
        Assert.Equal((Captured, Hash.ToLowerInvariant(), "Sgt. Price"), (read[0].CapturedAtUtc, read[0].Sha256, read[0].RecordedByName));
        Assert.Equal((null, "Officer Quill", null), (read[1].Sha256, read[1].RecordedByName, read[1].WithdrawnAtUtc));
        // No template is set, so nothing is linked.
        Assert.All(read, r => Assert.Null(r.Link));
    }

    [Fact]
    public async Task The_link_follows_the_agencys_template_for_the_system_and_moves_with_it()
    {
        var incident = await ReportAsync();
        await AddAsync(incident, "AX 1/a?b=c");
        await AddAsync(incident, "../admin", capturedAt: Captured.AddMinutes(1));
        await AddAsync(incident, "CAR-1", system: "InCarVideo", capturedAt: Captured.AddMinutes(2));
        await WithdrawAsync(incident, await AddAsync(incident, "AX-GONE", capturedAt: Captured.AddMinutes(3)));

        await SetTemplatesAsync("BodyWornCamera=https://video.example.gov/evidence/{id}");
        Assert.Equal(["https://video.example.gov/evidence/AX%201%2Fa%3Fb%3Dc", null, null, null], await LinksAsync());
        await SetTemplatesAsync("InCarVideo=https://car.example.gov/?clip={id}|BodyWornCamera=https://new.example.gov/{id}");
        Assert.Equal(["https://new.example.gov/AX%201%2Fa%3Fb%3Dc", null, "https://car.example.gov/?clip=CAR-1", null], await LinksAsync());
        await Assert.ThrowsAsync<ValidationException>(() => SetTemplatesAsync("BodyWornCamera=http://video.example.gov/{id}"));
        await SetTemplatesAsync("None");
        Assert.All(await LinksAsync(), Assert.Null);

        async Task<IEnumerable<string?>> LinksAsync() => (await ReadAsync(incident, includeWithdrawn: true)).Select(r => r.Link);
    }

    private Task SetTemplatesAsync(string value) => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.DigitalEvidenceLinkTemplates, value));

    [Fact]
    public async Task A_reference_is_added_and_withdrawn_until_the_report_is_voided_or_archived()
    {
        var incident = await ReportAsync();
        var number = 0;
        foreach (var status in Enum.GetValues<RecordStatus>().Where(s => s is not (RecordStatus.Voided or RecordStatus.Archived)))
        {
            await SetAsync(incident, status);
            await WithdrawAsync(incident, await AddAsync(incident, $"AX-{++number}"));
        }
        // While the report waits for review too (owner, 22 December 2026), and once it is approved.
        foreach (var review in new[] { ReviewStatuses.Pending, ReviewStatuses.Approved })
        {
            await SetReviewAsync(incident, review);
            await WithdrawAsync(incident, await AddAsync(incident, $"AX-{++number}"));
        }

        var kept = await AddAsync(incident, "AX-KEPT");
        foreach (var (status, refusal) in new[]
        {
            (RecordStatus.Archived, "The incident is archived and can no longer be changed."),
            (RecordStatus.Voided, "The incident has been voided and can no longer be changed."),
        })
        {
            await SetAsync(incident, status);
            await RefusedWithAsync(() => AddAsync(incident, "AX-LATE"), refusal);
            await RefusedWithAsync(() => WithdrawAsync(incident, kept), refusal);
            Assert.Equal(kept, Assert.Single(await ReadAsync(incident)).Id);
        }
        Assert.Equal(number + 1, (await ReadAsync(incident, includeWithdrawn: true)).Count);
    }

    [Fact]
    public async Task Naming_a_recording_changes_neither_the_reports_version_nor_its_authors()
    {
        var incident = await ReportAsync();
        await SetReviewAsync(incident, ReviewStatuses.Pending);
        await using var before = CreateDb();
        var was = await before.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident);

        ActAs(UserB, AgencyA);
        await WithdrawAsync(incident, await AddAsync(incident));

        await using var after = CreateDb();
        var now = await after.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident);
        Assert.Equal((was.ContentVersion, was.ReviewStatus, was.ModifiedAt), (now.ContentVersion, now.ReviewStatus, now.ModifiedAt));
        Assert.False(await after.IncidentContributors.AnyAsync(c => c.IncidentId == incident && c.UserId == UserB));
    }

    [Fact]
    public async Task The_same_id_in_the_same_system_is_refused_while_in_force_and_taken_again_once_withdrawn()
    {
        var incident = await ReportAsync();
        var first = await AddAsync(incident, "AX-1");

        Assert.Equal("digital-evidence.duplicate", await RefusedAsync(() => AddAsync(incident, " AX-1 ", category: "Search")));
        // Another system's id, an id that differs in case, and the same recording on another incident are others.
        await AddAsync(incident, "AX-1", system: "InCarVideo");
        await AddAsync(incident, "ax-1");
        await AddAsync(await CreateIncidentAsync(), "AX-1");

        await WithdrawAsync(incident, first);
        var again = await AddAsync(incident, "AX-1", category: "Search");
        Assert.Equal([first, again], (await ReadAsync(incident, includeWithdrawn: true)).Where(r => r.SystemCode == "BodyWornCamera" && r.ExternalId == "AX-1").Select(r => r.Id));
    }

    [Fact]
    public async Task A_withdrawn_reference_is_kept_with_who_when_and_why_and_is_withdrawn_once()
    {
        var incident = await ReportAsync();
        var reference = await AddAsync(incident);
        ActAs(UserB, AgencyA);
        await WithdrawAsync(incident, reference, "  Belongs to 26-1002.  ");

        Assert.Equal("digital-evidence.withdrawn", await RefusedAsync(() => WithdrawAsync(incident, reference)));
        Assert.Empty(await ReadAsync(incident));
        var kept = Assert.Single(await ReadAsync(incident, includeWithdrawn: true));
        Assert.Equal((reference, "AX-2026-0001", "Officer Quill"), (kept.Id, kept.ExternalId, kept.RecordedByName));
        Assert.Equal((UserB, "Sgt. Price", "Belongs to 26-1002."), (kept.WithdrawnByUserId, kept.WithdrawnByName, kept.WithdrawalReason));
        Assert.NotNull(kept.WithdrawnAtUtc);
    }

    [Fact]
    public async Task What_is_not_on_the_agencys_lists_or_not_readable_is_refused()
    {
        var incident = await ReportAsync();

        Assert.Equal("digital-evidence.system", await RefusedAsync(() => AddAsync(incident, system: "NoSuchSystem")));
        Assert.Equal("digital-evidence.category", await RefusedAsync(() => AddAsync(incident, category: "GeneralEvidence"))); // the property room's list
        await Assert.ThrowsAsync<ValidationException>(() => AddAsync(incident, "https://evidence.example.com/AX-1\u202E"));
        await Assert.ThrowsAsync<ValidationException>(() => AddAsync(incident, "AX\u200B-1"));
        await Assert.ThrowsAsync<ValidationException>(() => AddAsync(incident, new string('A', 101)));
        await Assert.ThrowsAsync<ValidationException>(() => AddAsync(incident, capturedAt: DateTime.UtcNow.AddHours(1)));
        await Assert.ThrowsAsync<ValidationException>(() => AddAsync(incident, sha256: "abc"));
        await Assert.ThrowsAsync<ValidationException>(async () => await WithdrawAsync(incident, await AddAsync(incident), "no"));

        Assert.Single(await ReadAsync(incident, includeWithdrawn: true));
    }

    [Fact]
    public async Task An_incident_takes_a_bounded_number_of_references_withdrawn_ones_included()
    {
        var incident = await ReportAsync();
        await WithdrawAsync(incident, await AddAsync(incident, "AX-0"));
        await using (var db = CreateDb())
        {
            var last = Enumerable.Range(1, DigitalEvidenceReference.MaxPerIncident - 2).Select(i => DigitalEvidenceReference.Add(
                JurisdictionId, AgencyA, incident, "BodyWornCamera", $"AX-{i}", "Arrest", Captured, null, UserA, DateTime.UtcNow)).ToList();
            last.ForEach(r => r.ClearDomainEvents());
            db.DigitalEvidenceReferences.AddRange(last);
            await db.SaveChangesAsync();
        }

        await AddAsync(incident, "AX-LAST");
        Assert.Equal("digital-evidence.limit", await RefusedAsync(() => AddAsync(incident, "AX-ONE-MORE")));
        await AddAsync(await CreateIncidentAsync(), "AX-ONE-MORE");
    }

    [Fact]
    public async Task Another_agencys_incident_a_restricted_one_and_another_incidents_reference_are_not_found()
    {
        var incident = await ReportAsync();
        var reference = await AddAsync(incident);
        var other = await CreateIncidentAsync();

        await RefusedWithAsync(() => WithdrawAsync(other, reference), "Digital evidence reference not found.");

        ActAs(UserB, AgencyB);
        await RefusedWithAsync(() => ReadAsync(incident));
        await RefusedWithAsync(() => AddAsync(incident, "AX-9"));
        await RefusedWithAsync(() => WithdrawAsync(incident, reference));

        ActAs(UserA, AgencyA);
        ActWith(Holder);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incident, RestrictionCategories.Sensitive, "Informant."));
        ActAs(UserB, AgencyA);
        ActWith(Holder.Where(p => p != Permissions.RestrictedSensitive).ToHashSet());
        await RefusedWithAsync(() => ReadAsync(incident));
        await RefusedWithAsync(() => AddAsync(incident, "AX-9"));
        await RefusedWithAsync(() => WithdrawAsync(incident, reference));
        await using var db = CreateDb();
        Assert.Null((await db.DigitalEvidenceReferences.IgnoreQueryFilters().AsNoTracking().SingleAsync()).WithdrawnAtUtc);
    }

    [Fact]
    public async Task An_id_that_names_a_victim_with_a_pseudonym_is_withheld_from_a_user_who_may_not_see_the_name()
    {
        ActWith(Holder);
        var incident = await ReportAsync();
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var pseudonym = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await SetTemplatesAsync("BodyWornCamera=https://video.example.gov/{id}");
        await AddAsync(incident, "AX-1");
        await AddAsync(incident, "APseudovictim20261201.mp4", capturedAt: Captured.AddMinutes(1));
        await WithdrawAsync(incident, await AddAsync(incident, "AX-3", capturedAt: Captured.AddMinutes(2)), "Alma Pseudovictim is not on this one, see AlmaP_0013.");
        // A file name with nothing in it that looks like an id, quoted in the reasons of its own row and of another.
        await WithdrawAsync(incident, await AddAsync(incident, "exam pseudovictima.mov", capturedAt: Captured.AddMinutes(3)), "Exam Pseudovictima.mov belongs to another report.");
        await WithdrawAsync(incident, await AddAsync(incident, "AX-5", capturedAt: Captured.AddMinutes(4)), "Should be exam pseudovictima.mov instead.");

        _audit.Clear();
        var full = await ReadAsync(incident, includeWithdrawn: true);
        Assert.Equal(["AX-1", "APseudovictim20261201.mp4", "AX-3", "exam pseudovictima.mov", "AX-5"], full.Select(r => r.ExternalId));
        Assert.All(full, r => Assert.False(r.ExternalIdWithheld));
        Assert.Equal(["https://video.example.gov/AX-1", "https://video.example.gov/APseudovictim20261201.mp4", null, null, null], full.Select(r => r.Link));
        Assert.Equal("Alma Pseudovictim is not on this one, see AlmaP_0013.", full[2].WithdrawalReason);
        Assert.True(NamesPseudonym(), "a holder saw the name, and the view's audit row does not say so");

        ActWith(WithoutPseudonyms);
        _audit.Clear();
        var screened = await ReadAsync(incident, includeWithdrawn: true);
        Assert.Equal([("AX-1", false), (null, true), ("AX-3", false), (null, true), ("AX-5", false)], screened.Select(r => (r.ExternalId, r.ExternalIdWithheld)));
        Assert.Equal(["[A.B.] is not on this one, see [Withheld]", "[Withheld] belongs to another report.", "Should be [Withheld] instead."],
            screened.Where(r => r.WithdrawalReason is not null).Select(r => r.WithdrawalReason));
        Assert.Equal(["https://video.example.gov/AX-1", null, null, null, null], screened.Select(r => r.Link));
        Assert.False(NamesPseudonym());

        bool NamesPseudonym() => Assert.Single(_audit.Entries, e => e.RequestName == nameof(GetDigitalEvidenceReferencesQuery))
            .Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonym));
    }

    [Theory]
    [InlineData("JDoe", "Wrong incident number typed.")] // the id alone
    [InlineData("AX-1", "It shows janedoe7 instead.")] // the reason alone
    [InlineData("AX-1", "It shows janedoe7 \uFFFE instead.")] // with what Unicode calls no character, which the read must not trip on
    public async Task A_holder_who_is_shown_a_name_in_an_id_or_in_a_reason_is_recorded_as_having_seen_it(string id, string reason)
    {
        ActWith(Holder);
        var incident = await ReportAsync();
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, await CreateNameAsync("Doe", "Jane", new DateTime(1980, 6, 1)),
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var pseudonym = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await WithdrawAsync(incident, await AddAsync(incident, id), reason);
        _audit.Clear();

        await ReadAsync(incident, includeWithdrawn: true);

        Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonym), Assert.Single(_audit.Entries).Subjects);
    }

    [Fact]
    public async Task Each_change_row_names_the_incident_and_holds_no_hash_and_an_id_or_a_reason_only_among_its_values()
    {
        var incident = await ReportAsync();
        var reference = await AddAsync(incident, "AX-SECRET-77", sha256: Hash);
        await WithdrawAsync(incident, reference, "Typed for Jane Roe.");

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.AggregateId == reference).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            var text = r.Payload + r.Message;
            Assert.Contains(incident.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Hash, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("AX-SECRET-77", AuditLogValues.WithoutValues(r.Payload) + r.Message);
            Assert.DoesNotContain("Jane Roe", AuditLogValues.WithoutValues(r.Payload) + r.Message);
        });
        // The id and the reason are among the values, which take opening the incident and seeing any protected name.
        Assert.Single(rows, r => r.Payload.Contains("\"AX-SECRET-77\"", StringComparison.Ordinal));
        Assert.Single(rows, r => r.Payload.Contains("Typed for Jane Roe.", StringComparison.Ordinal));
    }
}
