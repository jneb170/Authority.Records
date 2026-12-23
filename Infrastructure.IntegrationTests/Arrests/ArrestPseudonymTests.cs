using System.Data.Common;
using Infrastructure.IntegrationTests.Attachments;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.RestoreNarrative;
using Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Narratives.Queries.GetNarrativeById;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.Arrests;

/// <summary>
/// Roadmap 1.27: what an arrest holds is shown under the pseudonyms of the incidents it is linked to, so a reader without
/// <c>records.pseudonym</c> does not take the arrest off one to read the name: not while a narrative of the arrest names the victim, nor while
/// the arrest has a file. The custody record's names are in <see cref="JuvenileCustodyPseudonymTests"/>.
/// </summary>
public sealed class ArrestPseudonymTests : ArrestCustodyHarness, IAsyncLifetime
{
    private const string Written = "Alma Pseudovictim said he followed her home.";
    private const string Shown = "[A.B.] said he followed her home.";
    private static readonly IReadOnlySet<string> Holder = Permissions.All.ToHashSet();
    private static readonly IReadOnlySet<string> NonHolder = Permissions.All.Except([Permissions.RecordsPseudonym]).ToHashSet();

    private readonly TestUploads _uploads = new();
    private readonly OtherSave _otherSave = new();

    public ArrestPseudonymTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
        services.ConfigureDbContext<SqliteTestAppDbContext>(o => o.AddInterceptors(_otherSave));
    }

    /// <summary>Another request's save, committed while the next one that reads an arrest's links has read the arrest and not yet its links.</summary>
    private sealed class OtherSave : DbCommandInterceptor
    {
        public Func<Task>? Next { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Next is { } save && command.CommandText.Contains("FROM \"IncidentArrestLinks\"", StringComparison.Ordinal))
            {
                Next = null;
                await save();
            }
            return result;
        }
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    /// <summary>An arrest linked to a report on which Alma Pseudovictim is a victim with the pseudonym "A.B.".</summary>
    private async Task<(Guid ArrestId, Guid IncidentId)> OnTheReportAsync()
    {
        var arrestId = await ArrestAsync();
        return (arrestId, await LinkedWithVictimAsync(arrestId, "Pseudovictim", "Alma", "A.B."));
    }

    private async Task<Guid> LinkedWithVictimAsync(Guid arrestId, string last, string first, string pseudonym)
    {
        var incidentId = await LinkedAsync(arrestId);
        var victim = await CreateNameAsync(last, first, new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, pseudonym, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 6, 10)));
        return incidentId;
    }

    private async Task<Guid> LinkedAsync(Guid arrestId)
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-APN"));
        await using var db = CreateDb();
        db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrestId, UserA));
        await db.SaveChangesAsync();
        return incidentId;
    }

    private async Task<Guid> NarrativeAsync(Guid arrestId, string title, string content)
    {
        var number = await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, title, content));
        await using var db = CreateDb();
        return await db.Narratives.Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
    }

    private async Task<NarrativeDto> NarrativeAsync(Guid id) => (await Send(new GetNarrativeByIdQuery(id)))!;

    private async Task<Guid> FileAsync(Guid arrestId) =>
        (await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Arrest, arrestId, await _uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Statement"))).Id;

    private static async Task AssertHeldAsync(string message, Func<Task> unlink)
    {
        var refused = await Assert.ThrowsAsync<DomainException>(unlink);
        Assert.Equal((ArrestPseudonyms.HeldCode, message), (refused.Code, refused.Message));
    }

    private async Task<bool> IsLinkedAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        return await db.IncidentArrestLinks.AnyAsync(l => l.ArrestId == arrestId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_one_who_may_see_the_name_takes_the_arrest_off_while_a_narrative_names_the_victim(bool byThePage)
    {
        var (arrestId, _) = await OnTheReportAsync();
        var id = await NarrativeAsync(arrestId, "Arrest", Written);

        ActWith(NonHolder);
        Assert.Equal(Shown, (await NarrativeAsync(id)).Content);
        await AssertHeldAsync(ArrestPseudonyms.NarrativeHeldMessage, () => UnlinkAsync(arrestId, byThePage));
        Assert.True(await IsLinkedAsync(arrestId));
        Assert.Equal(Shown, (await NarrativeAsync(id)).Content);
        Assert.Equal(Shown, Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, arrestId))).Content);

        ActWith(Holder);
        await UnlinkAsync(arrestId, byThePage);
        Assert.False(await IsLinkedAsync(arrestId));
    }

    [Fact]
    public async Task A_title_that_names_the_victim_keeps_the_arrest_there_too()
    {
        var (arrestId, _) = await OnTheReportAsync();
        await NarrativeAsync(arrestId, "Statement of Pseudovictim", "He followed her home.");
        ActWith(NonHolder);
        await AssertHeldAsync(ArrestPseudonyms.NarrativeHeldMessage, () => UnlinkAsync(arrestId, byThePage: true));
    }

    /// <summary>A narrative its writer deletes, and restores once the arrest is off the incident, would be read in full.</summary>
    [Fact]
    public async Task A_deleted_narrative_keeps_the_arrest_there_since_it_may_be_restored()
    {
        var (arrestId, _) = await OnTheReportAsync();
        var id = await NarrativeAsync(arrestId, "Arrest", Written);
        ActWith(NonHolder);
        await Send(new SoftDeleteNarrativeCommand(id));
        await AssertHeldAsync(ArrestPseudonyms.NarrativeHeldMessage, () => UnlinkAsync(arrestId, byThePage: true));
        await Send(new RestoreNarrativeCommand(id));
        Assert.Equal(Shown, (await NarrativeAsync(id)).Content);
    }

    /// <summary>What a form was shown replaced would be saved as the text once nothing is replaced. A form that was shown nothing replaced stays good.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_form_loaded_before_a_holder_took_the_arrest_off_is_refused_as_stale(bool byThePage)
    {
        var (arrestId, _) = await OnTheReportAsync();
        var naming = await NarrativeAsync(arrestId, "Arrest", Written);
        var other = await NarrativeAsync(arrestId, "Transport", "Taken to the county jail.");
        ActWith(NonHolder);
        await Send(new AcquireNarrativeLockCommand(naming));
        await Send(new AcquireNarrativeLockCommand(other));
        var (loadedNaming, loadedOther) = (await NarrativeAsync(naming), await NarrativeAsync(other));

        ActWith(Holder);
        await UnlinkAsync(arrestId, byThePage);

        ActWith(NonHolder);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new UpdateNarrativeContentCommand(naming, loadedNaming.Title, loadedNaming.Content, loadedNaming.Version)));
        Assert.Equal(Written, (await NarrativeAsync(naming)).Content);
        await Send(new UpdateNarrativeContentCommand(other, loadedOther.Title, "Taken to the city jail.", loadedOther.Version));
        Assert.Equal("Taken to the city jail.", (await NarrativeAsync(other)).Content);
    }

    /// <summary>
    /// A name is shown only to one who may see it on every incident of the arrest with a pseudonym, so leaving one can show them the victim
    /// of another. It names nobody on the incident it leaves, so whoever may change the arrest takes it off.
    /// </summary>
    [Fact]
    public async Task A_form_is_stale_too_when_it_hid_the_victim_of_an_incident_the_arrest_stays_on()
    {
        ActAs(UserB, AgencyA);
        var (arrestId, _) = await OnTheReportAsync();
        ActAs(UserA, AgencyA);
        var left = await LinkedWithVictimAsync(arrestId, "Othervictim", "Nora", "C.D.");
        var id = await NarrativeAsync(arrestId, "Arrest", Written);

        // Whoever may see the names on their own reports alone.
        var ownOnly = new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own };
        ActAs(UserB, AgencyA);
        ActWith(Holder, ownOnly);
        await Send(new AcquireNarrativeLockCommand(id));
        var loaded = await NarrativeAsync(id);
        Assert.Equal(Shown, loaded.Content);

        ActAs(UserA, AgencyA);
        ActWith(NonHolder);
        await Send(new UnlinkArrestFromIncidentCommand(arrestId, left));

        ActAs(UserB, AgencyA);
        ActWith(Holder, ownOnly);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new UpdateNarrativeContentCommand(id, loaded.Title, loaded.Content, loaded.Version)));
        Assert.Equal(Written, (await NarrativeAsync(id)).Content);
    }

    /// <summary>One who may see the names on their own reports alone takes the arrest off one of those, and off nobody else's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_holder_whose_grant_does_not_cover_the_incident_is_refused_as_one_without_it(bool aFile)
    {
        var (arrestId, _) = await OnTheReportAsync();
        if (aFile)
            await FileAsync(arrestId);
        else
            await NarrativeAsync(arrestId, "Arrest", Written);

        var ownOnly = new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own };
        ActAs(UserB, AgencyA);
        ActWith(Holder, ownOnly);
        await AssertHeldAsync(aFile ? ArrestPseudonyms.FileHeldMessage : ArrestPseudonyms.NarrativeHeldMessage, () => UnlinkAsync(arrestId, byThePage: true));

        ActAs(UserA, AgencyA);
        ActWith(Holder, ownOnly);
        await UnlinkAsync(arrestId, byThePage: true);
        Assert.False(await IsLinkedAsync(arrestId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_arrest_that_holds_nothing_of_the_victims_is_taken_off_by_whoever_may_change_it(bool byThePage)
    {
        var (arrestId, _) = await OnTheReportAsync();
        var id = await NarrativeAsync(arrestId, "Transport", "Taken to the county jail.");
        ActWith(NonHolder);
        var version = (await NarrativeAsync(id)).Version;
        await UnlinkAsync(arrestId, byThePage);
        Assert.False(await IsLinkedAsync(arrestId));
        Assert.Equal(version, (await NarrativeAsync(id)).Version);
    }

    /// <summary>The pseudonyms of the incident it stays on still replace the name, so another is left as before.</summary>
    [Fact]
    public async Task Another_incident_with_no_pseudonym_is_left_and_the_name_stays_hidden()
    {
        var (arrestId, protectedIncident) = await OnTheReportAsync();
        var ordinary = await LinkedAsync(arrestId);
        var id = await NarrativeAsync(arrestId, "Arrest", Written);
        await FileAsync(arrestId);
        ActWith(NonHolder);
        var before = await NarrativeAsync(id);
        await Send(new UnlinkArrestFromIncidentCommand(arrestId, ordinary));
        var after = await NarrativeAsync(id);
        Assert.Equal((Shown, before.Version), (after.Content, after.Version));
        await AssertHeldAsync(ArrestPseudonyms.NarrativeHeldMessage, () => Send(new UnlinkArrestFromIncidentCommand(arrestId, protectedIncident)));
    }

    /// <summary>Unlinked, the primary incident stays the arrest's; a save that sets another or none is what takes the arrest off it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_primary_incident_with_no_link_is_left_as_a_linked_one_is(bool forAnother)
    {
        var (arrestId, incidentId) = await OnTheReportAsync();
        var id = await NarrativeAsync(arrestId, "Arrest", Written);
        Guid? other = forAnother ? await CreateIncidentAsync(number: NextIncidentNumber("26-APN")) : null;
        await SavePageAsync(arrestId, incidentId);

        ActWith(NonHolder);
        await Send(new UnlinkArrestFromIncidentCommand(arrestId, incidentId));
        Assert.False(await IsLinkedAsync(arrestId));
        Assert.Equal(Shown, (await NarrativeAsync(id)).Content);
        await AssertHeldAsync(ArrestPseudonyms.NarrativeHeldMessage, () => SavePageAsync(arrestId, other));
        Assert.Equal(Shown, (await NarrativeAsync(id)).Content);

        ActWith(Holder);
        await SavePageAsync(arrestId, other);
        Assert.Equal(Written, (await NarrativeAsync(id)).Content);
    }

    /// <summary>
    /// The unlink leaves the primary incident the arrest's, and the save that empties it leaves the link, so neither alone takes the arrest off
    /// and neither is refused. Sent at once, they would between them.
    /// </summary>
    [Fact]
    public async Task An_unlink_and_a_new_primary_incident_at_the_same_moment_do_not_take_it_off_between_them()
    {
        var (arrestId, incidentId) = await OnTheReportAsync();
        var id = await NarrativeAsync(arrestId, "Arrest", Written);
        await SavePageAsync(arrestId, incidentId);

        ActWith(NonHolder);
        _otherSave.Next = () => SavePageAsync(arrestId, null);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Send(new UnlinkArrestFromIncidentCommand(arrestId, incidentId)));
        Assert.Null(_otherSave.Next);
        Assert.True(await IsLinkedAsync(arrestId));
        Assert.Equal(Shown, (await NarrativeAsync(id)).Content);
        await AssertHeldAsync(ArrestPseudonyms.NarrativeHeldMessage, () => Send(new UnlinkArrestFromIncidentCommand(arrestId, incidentId)));
    }

    /// <summary>
    /// Taking the arrest off an incident is no change to what its report says, so it neither needs an amendment of an approved one nor makes
    /// whoever does it an author, though it moves the narrative's version. While the report waits for review it is refused, as before.
    /// </summary>
    [Fact]
    public async Task The_narratives_version_moves_without_a_change_to_the_arrest_report()
    {
        var (arrestId, _) = await OnTheReportAsync();
        var id = await NarrativeAsync(arrestId, "Arrest", Written);
        var version = (await NarrativeAsync(id)).Version;
        ActAs(UserB, AgencyA);
        ActWith(Holder);

        await ReviewIsAsync(arrestId, ReviewStatuses.Pending);
        Assert.Equal("arrest.review.pending", (await Assert.ThrowsAsync<DomainException>(() => UnlinkAsync(arrestId, byThePage: false))).Code);
        await ReviewIsAsync(arrestId, ReviewStatuses.Approved);
        await UnlinkAsync(arrestId, byThePage: false);

        Assert.NotEqual(version, (await NarrativeAsync(id)).Version);
        await using var db = CreateDb();
        Assert.Equal(ReviewStatuses.Approved, await db.Arrests.Where(a => a.Id == arrestId).Select(a => a.ReviewStatus).SingleAsync());
        Assert.False(await db.ArrestContributors.AnyAsync(c => c.ArrestId == arrestId && c.UserId == UserB));
        Assert.NotEqual(UserB, await db.Narratives.Where(n => n.Id == id).Select(n => n.ModifiedBy).SingleAsync());
    }

    private async Task ReviewIsAsync(Guid arrestId, string status)
    {
        await using var db = CreateDb();
        await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(u => u.SetProperty(a => a.ReviewStatus, status));
    }

    /// <summary>Nothing reads a name in a file, so any file holds the arrest there, a removed one too: it may be restored.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Only_one_who_may_see_the_name_takes_the_arrest_off_while_it_has_a_file(bool byThePage, bool removed)
    {
        var (arrestId, _) = await OnTheReportAsync();
        var file = await FileAsync(arrestId);
        if (removed)
            await Send(new RemoveAttachmentCommand(file, "Wrong record."));

        ActWith(NonHolder);
        await AssertHeldAsync(ArrestPseudonyms.FileHeldMessage, () => UnlinkAsync(arrestId, byThePage));
        Assert.True(await IsLinkedAsync(arrestId));
        if (!removed)
            Assert.True(Assert.Single((await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Arrest, arrestId))).Items).Withheld);

        ActWith(Holder);
        await UnlinkAsync(arrestId, byThePage);
        Assert.False(await IsLinkedAsync(arrestId));
    }
}
