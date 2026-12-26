using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The agencies' hazard notes on places (roadmap 1.12 PR 7, D17) through the real pipeline: who reads one, what another agency learns of it, whose
/// report it says it came from, how long it is shown, whose name in it is hidden, and what the audit log keeps.
/// </summary>
public sealed class PremiseNoteFlowTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    /// <summary>The agency's own list of kinds: another agency's words for the same code are its own.</summary>
    private async Task KindsAsync(Guid agencyId, params (string Value, string Label)[] kinds)
    {
        await using var db = CreateDb();
        for (var i = 0; i < kinds.Length; i++)
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, agencyId, PicklistTypes.PremiseHazard, kinds[i].Value, kinds[i].Label, i + 1, isSystemDefault: true));
        await db.SaveChangesAsync();
    }

    private async Task SetAsync(Guid agencyId, string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agencyId, key, value));
        await db.SaveChangesAsync();
    }

    /// <summary>A place, with agency A's list of kinds.</summary>
    private async Task<Guid> PlaceAsync()
    {
        ActAs(UserA, AgencyA);
        await KindsAsync(AgencyA, ("Weapons", "Weapons history"), ("Dog", "Dog"), ("AccessCode", "Gate code"));
        return await CreateLocationAsync();
    }

    private Task<Guid> WriteAsync(
        Guid place, string category = "Dog", string? remarks = null, Guid? report = null, string reportType = InvolvementOwnerTypes.Incident) =>
        Send(new WritePremiseNoteCommand(place, category, remarks, report is null ? PremiseNoteSources.Officer : PremiseNoteSources.Report,
            report is null ? null : reportType, report));

    private async Task<PremiseNotesDto> ReadAsync(Guid place, bool past = false) => (await Send(new GetPremiseNotesQuery(place, past)))!;

    /// <summary>As if the note had been written so long ago that its review day is <paramref name="days"/> days past, on the agency's calendar.</summary>
    private async Task ReviewWasDueAsync(Guid note, int days)
    {
        using var scope = Provider.CreateScope();
        var today = DateOnly.FromDateTime(scope.ServiceProvider.GetRequiredService<IAgencyWallClock>().Now);
        await using var db = CreateDb();
        await db.PremiseNotes.IgnoreQueryFilters().Where(n => n.Id == note).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReviewOn, today.AddDays(-days)));
    }

    private Task ChangeAsync(Guid place, PremiseNoteDto note, string? category = null, string? remarks = null) =>
        Send(new ChangePremiseNoteCommand(place, note.Id, category ?? note.CategoryCode, remarks ?? note.Remarks, note.Version));

    private Task RemoveAsync(Guid place, PremiseNoteDto note, string reason) => Send(new RemovePremiseNoteCommand(place, note.Id, reason, note.Version));

    [Fact]
    public async Task An_agency_reads_its_own_notes_the_most_dangerous_kind_first()
    {
        var place = await PlaceAsync();
        await WriteAsync(place, "Dog", "Large dog");
        await WriteAsync(place, "AccessCode", "Side door 4417");
        await WriteAsync(place, "Weapons", "Rifles in the garage");

        // Another officer of the agency, who may read locations and no more.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.LocationRead });
        var read = await ReadAsync(place);
        Assert.Equal(["Weapons history", "Dog", "Gate code"], read.Notes.Select(n => n.Category));
        Assert.Equal(("Rifles in the garage", PremiseNoteSources.Officer, UserA, PremiseNoteStates.Current),
            (read.Notes[0].Remarks, read.Notes[0].SourceType, read.Notes[0].WrittenByUserId, read.Notes[0].State));
        Assert.Empty(read.Shared);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => WriteAsync(place));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ChangeAsync(place, read.Notes[0]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RemoveAsync(place, read.Notes[0], "Gone"));
        // What went out of view is for those who can review or remove it.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ReadAsync(place, past: true));

        ActWith(Permissions.Agency.Except([Permissions.LocationRead]).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ReadAsync(place));
    }

    [Fact]
    public async Task Another_agency_learns_of_a_note_only_where_its_own_agency_shares_it_and_never_who_wrote_it_or_why()
    {
        var place = await PlaceAsync();
        var incident = await CreateIncidentAsync();
        var note = await WriteAsync(place, "Dog", "Large dog", incident);
        await WriteAsync(place, "Weapons", "Rifles");
        var read = (await ReadAsync(place)).Notes;
        await RemoveAsync(place, read[0], "Sold");
        // As the note was shown to its own agency: nothing but the agency keeps the other out.
        var version = read[1].Version;
        UserNames[UserA] = "Officer Adams";

        // Off, the default: nothing, not even that there is a note. Its id opens nothing.
        ActAs(UserB, AgencyB);
        await KindsAsync(AgencyB, ("Dog", "Vicious animal"), ("Medical", "Medical"));
        Assert.Equal((0, 0), ((await ReadAsync(place, past: true)).Notes.Count, (await ReadAsync(place)).Shared.Count));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RemovePremiseNoteCommand(place, note, "Not ours", version)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ChangePremiseNoteCommand(place, note, "Dog", "Cat", version)));

        await SetAsync(AgencyA, ConfigurationKeys.PremiseNotesSharedInJurisdiction, AttachmentSettingValues.On);
        var answer = await ReadAsync(place, past: true);
        var shared = Assert.Single(answer.Shared);
        Assert.Empty(answer.Notes);
        // The kind in the writing agency's own words.
        Assert.Equal(("Dog", "Dog", "Large dog", PremiseNoteStates.Current), (shared.CategoryCode, shared.Category, shared.Remarks, shared.State));
        Assert.Equal(["AgencyName", "Category", "CategoryCode", "Remarks", "ReviewOn", "State"],
            typeof(SharedPremiseNoteDto).GetProperties().Select(p => p.Name).Order());
        // Its id still opens nothing, and its own notes are its own to share.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RemovePremiseNoteCommand(place, note, "Not ours", version)));
        await WriteAsync(place, "Medical", "Oxygen tanks");

        ActAs(UserA, AgencyA);
        Assert.Equal((1, 0), ((await ReadAsync(place)).Notes.Count, (await ReadAsync(place)).Shared.Count));
    }

    [Fact]
    public async Task A_note_learned_from_a_report_that_a_court_sealed_or_removed_is_the_custodians_alone()
    {
        var place = await PlaceAsync();
        var incident = await CreateIncidentAsync();
        await WriteAsync(place, "Dog", "Large dog", incident);
        var seen = Assert.Single((await ReadAsync(place)).Notes);
        await SetAsync(AgencyA, ConfigurationKeys.PremiseNotesSharedInJurisdiction, AttachmentSettingValues.On);
        await SealAsync(RestrictableRecordTypes.Incident, incident);

        // Another agency is told nothing, its own custodian of records included.
        ActAs(UserB, AgencyB);
        ActWith(Permissions.All.ToHashSet());
        Assert.Empty((await ReadAsync(place)).Shared);

        // What it says came from the report: to its own officers there is no such note, out of view or to change either.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet());
        Assert.Empty((await ReadAsync(place, past: true)).Notes);
        foreach (var change in new Func<Task>[] { () => ChangeAsync(place, seen), () => RemoveAsync(place, seen, "No dog") })
            Assert.Equal("Hazard note not found.", (await Assert.ThrowsAsync<InvalidOperationException>(change)).Message);
        ActWith(Permissions.All.ToHashSet()); // the custodian of records
        var note = Assert.Single((await ReadAsync(place)).Notes);
        Assert.Equal((InvolvementOwnerTypes.Incident, incident, "Large dog"), (note.SourceOwnerType, note.SourceOwnerId, note.Remarks));

        await SealAsync(RestrictableRecordTypes.Incident, incident, sealedNow: false);
        ActAs(UserB, AgencyB);
        ActWith(null);
        Assert.Single((await ReadAsync(place)).Shared);

        // A court order that removes the report empties the source: the note does not come back for having lost it, to another agency or to officers.
        await using (var db = CreateDb())
            await db.PremiseNotes.IgnoreQueryFilters().ExecuteUpdateAsync(n => n
                .SetProperty(x => x.SourceOwnerType, (string?)null).SetProperty(x => x.SourceOwnerId, (Guid?)null));
        Assert.Empty((await ReadAsync(place)).Shared);
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet());
        Assert.Empty((await ReadAsync(place, past: true)).Notes);
        ActWith(Permissions.All.ToHashSet());
        var left = Assert.Single((await ReadAsync(place)).Notes);
        Assert.Equal((PremiseNoteSources.Report, null, "Large dog"), (left.SourceType, left.SourceOwnerId, left.Remarks));
        await RemoveAsync(place, left, "Written again about the place");
    }

    [Fact]
    public async Task The_report_it_came_from_is_told_only_to_who_can_open_it()
    {
        var place = await PlaceAsync();
        var incident = await CreateIncidentAsync();
        var note = await WriteAsync(place, "Dog", null, incident);
        Assert.Equal((PremiseNoteSources.Report, InvolvementOwnerTypes.Incident, incident), await SourceAsync(place));

        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(incident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Juvenile, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedJuvenile]).ToHashSet());
        Assert.Equal((PremiseNoteSources.Report, null, null), await SourceAsync(place));
        // Nor may they name it as the source of another, or learn that it is there.
        Assert.Equal("Incident record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => WriteAsync(place, "Dog", null, incident))).Message);

        // Whoever cannot read any report is told no more, and a review by them keeps the source.
        ActWith(new HashSet<string> { Permissions.LocationRead, Permissions.LocationWrite });
        Assert.Equal((PremiseNoteSources.Report, null, null), await SourceAsync(place));
        await ChangeAsync(place, Assert.Single((await ReadAsync(place)).Notes));
        await using (var db = CreateDb())
            Assert.Equal(incident, (await db.PremiseNotes.IgnoreQueryFilters().SingleAsync(n => n.Id == note)).SourceOwnerId);

        // Another agency's report is none of this one's.
        ActAs(UserB, AgencyB);
        ActWith(null);
        await KindsAsync(AgencyB, ("Dog", "Dog"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => WriteAsync(place, "Dog", null, incident));
        // Only a note from a report names one, and one of a report is of one report.
        await Assert.ThrowsAsync<ValidationException>(() => Send(new WritePremiseNoteCommand(place, "Dog", null, PremiseNoteSources.Officer, InvolvementOwnerTypes.Incident, incident)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new WritePremiseNoteCommand(place, "Dog", null, PremiseNoteSources.Report, InvolvementOwnerTypes.Incident)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new WritePremiseNoteCommand(place, "Dog", null, PremiseNoteSources.Report)));
    }

    [Fact]
    public async Task A_note_nobody_reviewed_is_marked_then_out_of_view_and_a_review_brings_it_back()
    {
        var place = await PlaceAsync();
        await SetAsync(AgencyA, ConfigurationKeys.PremiseNotesSharedInJurisdiction, AttachmentSettingValues.On);
        await SetAsync(AgencyA, ConfigurationKeys.PremiseNoteReviewMonths, "6");
        await SetAsync(AgencyA, ConfigurationKeys.PremiseNoteLapseDays, "30");
        var note = await WriteAsync(place, "Dog", "Large dog");
        var today = Today();
        Assert.Equal(today.AddMonths(6), Assert.Single((await ReadAsync(place)).Notes).ReviewOn);

        async Task<(string?, string?)> StatesAsync()
        {
            ActAs(UserA, AgencyA);
            var own = (await ReadAsync(place)).Notes.SingleOrDefault()?.State;
            ActAs(UserB, AgencyB);
            var shared = (await ReadAsync(place)).Shared.SingleOrDefault()?.State;
            ActAs(UserA, AgencyA);
            return (own, shared);
        }
        await ReviewWasDueAsync(note, 0);
        Assert.Equal((PremiseNoteStates.Current, PremiseNoteStates.Current), await StatesAsync());
        await ReviewWasDueAsync(note, 29);
        Assert.Equal((PremiseNoteStates.DueForReview, PremiseNoteStates.DueForReview), await StatesAsync());
        await ReviewWasDueAsync(note, 30);
        // The days are the writing agency's: another's setting neither hides nor keeps them.
        await SetAsync(AgencyB, ConfigurationKeys.PremiseNoteLapseDays, "365");
        Assert.Equal((null, null), await StatesAsync());

        var past = Assert.Single((await ReadAsync(place, past: true)).Notes);
        Assert.Equal((PremiseNoteStates.Lapsed, today), (past.State, past.LapsesOn));
        await ChangeAsync(place, past);
        var reviewed = Assert.Single((await ReadAsync(place)).Notes);
        Assert.Equal((PremiseNoteStates.Current, today.AddMonths(6), UserA, "Large dog"),
            (reviewed.State, reviewed.ReviewOn, reviewed.ReviewedByUserId, reviewed.Remarks));
    }

    [Fact]
    public async Task A_shared_note_is_due_and_lapses_by_the_calendar_of_the_agency_that_wrote_it()
    {
        // 26 hours apart, so whatever the time is, it is a later day for the agency that wrote the note.
        await SetAsync(AgencyA, ConfigurationKeys.TimeZoneId, "Pacific/Kiritimati");
        await SetAsync(AgencyB, ConfigurationKeys.TimeZoneId, "Etc/GMT+12");
        await SetAsync(AgencyA, ConfigurationKeys.PremiseNotesSharedInJurisdiction, AttachmentSettingValues.On);
        await SetAsync(AgencyA, ConfigurationKeys.PremiseNoteLapseDays, "30");
        var place = await PlaceAsync();
        var note = await WriteAsync(place, "Dog", "Large dog");
        async Task<string?> SharedStateAsync(int daysPast)
        {
            ActAs(UserA, AgencyA);
            await ReviewWasDueAsync(note, daysPast);
            ActAs(UserB, AgencyB);
            return (await ReadAsync(place)).Shared.SingleOrDefault()?.State;
        }

        Assert.Equal(PremiseNoteStates.Current, await SharedStateAsync(0));
        Assert.Equal(PremiseNoteStates.DueForReview, await SharedStateAsync(1));
        Assert.Equal(PremiseNoteStates.DueForReview, await SharedStateAsync(29));
        Assert.Null(await SharedStateAsync(30));
    }

    private DateOnly Today()
    {
        using var scope = Provider.CreateScope();
        return DateOnly.FromDateTime(scope.ServiceProvider.GetRequiredService<IAgencyWallClock>().Now);
    }

    [Fact]
    public async Task A_change_is_made_to_the_note_that_was_read_and_a_removed_one_is_kept_with_its_reason()
    {
        var place = await PlaceAsync();
        await WriteAsync(place, "Dog", "Large dog");
        var opened = Assert.Single((await ReadAsync(place)).Notes);
        await ChangeAsync(place, opened, "Weapons", "Rifles");

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => ChangeAsync(place, opened));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new ChangePremiseNoteCommand(place, opened.Id, "Dog", null, null)));
        // Nor does a removal: whoever read of a dog does not take a warning of rifles out of view.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => RemoveAsync(place, opened, "The dog died"));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new RemovePremiseNoteCommand(place, opened.Id, "The dog died", null)));
        var changed = Assert.Single((await ReadAsync(place)).Notes);
        Assert.Equal(("Weapons", "Rifles"), (changed.CategoryCode, changed.Remarks));

        // A kind is one the agency has: not another agency's, nor one it took off its list, which a note there is may keep.
        await KindsAsync(AgencyB, ("Medical", "Medical"));
        Assert.Equal("premise-note.category", (await Assert.ThrowsAsync<DomainException>(() => WriteAsync(place, "Medical"))).Code);
        await using (var db = CreateDb())
            await db.PicklistItems.Where(p => p.PicklistType == PicklistTypes.PremiseHazard && p.Value == "Weapons").ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false));
        Assert.Equal("premise-note.category", (await Assert.ThrowsAsync<DomainException>(() => WriteAsync(place, "Weapons"))).Code);
        await ChangeAsync(place, changed, remarks: "Two rifles");
        Assert.Equal(("Weapons history", "Two rifles"), (await ReadAsync(place)).Notes.Select(n => (n.Category, n.Remarks)).Single());

        await RemoveAsync(place, Assert.Single((await ReadAsync(place)).Notes), "The owner sold them");
        Assert.Empty((await ReadAsync(place)).Notes);
        var kept = Assert.Single((await ReadAsync(place, past: true)).Notes);
        Assert.Equal((PremiseNoteStates.Removed, "The owner sold them", "Two rifles", UserA), (kept.State, kept.RemovedReason, kept.Remarks, kept.RemovedByUserId));
        Assert.Equal("premise-note.removed", (await Assert.ThrowsAsync<DomainException>(() => ChangeAsync(place, kept))).Code);

        // A note is on its own place, and a place that is not there has none.
        var elsewhere = await CreateLocationAsync("Oak St");
        await WriteAsync(elsewhere, "Dog");
        var other = Assert.Single((await ReadAsync(elsewhere)).Notes);
        Assert.Equal("Hazard note not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => RemoveAsync(place, other, "Wrong place"))).Message);
        await using (var db = CreateDb())
            await db.Locations.Where(l => l.Id == elsewhere).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsDeleted, true));
        Assert.Null(await Send(new GetPremiseNotesQuery(elsewhere)));
        Assert.Equal("Location record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => WriteAsync(elsewhere))).Message);
    }

    /// <summary>Alma Quellinger, a victim with a pseudonym, whose home the place is.</summary>
    private async Task<(Guid Place, Guid Incident)> ProtectedHomeAsync()
    {
        var place = await PlaceAsync();
        ActWith(Holder);
        var victim = await CreateNameAsync("Quellinger", "Alma", new DateTime(1980, 6, 1));
        await Send(new AcquireNameLockCommand(victim));
        await Send(new SaveNameAddressCommand(victim, null, place, null, null, null));
        await Send(new ReleaseNameLockCommand(victim));
        var incident = await CreateIncidentAsync();
        await ProtectAsync(incident, victim, "A.B.");
        return (place, incident);
    }

    /// <summary>Puts the person on the incident as a victim with a pseudonym.</summary>
    private async Task ProtectAsync(Guid incident, Guid victim, string pseudonym)
    {
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, pseudonym, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
    }

    [Fact]
    public async Task A_protected_name_in_a_note_is_hidden_as_in_the_places_comments_and_no_save_loses_it()
    {
        var (place, incident) = await ProtectedHomeAsync();
        var id = await WriteAsync(place, "Dog", "Ask Alma Quellinger to hold the dog", incident);
        await WriteAsync(place, "Weapons", null);
        await RemoveAsync(place, (await ReadAsync(place)).Notes[0], "Quellinger sold them");

        ActWith(NonHolder);
        var shown = (await ReadAsync(place, past: true)).Notes;
        Assert.Equal(["Ask [Withheld] to hold the dog", null], shown.Select(n => n.Remarks));
        Assert.Equal("[Withheld] sold them", shown[1].RemovedReason);
        // The report leads to her, and the place is her home: it is told as a report alone, though they could open it.
        Assert.Equal((PremiseNoteSources.Report, null, null), (shown[0].SourceType, shown[0].SourceOwnerType, shown[0].SourceOwnerId));

        // Reviewed as it was shown, it keeps her name; changed, it is refused, whatever it says.
        var refused = await Assert.ThrowsAsync<ValidationException>(() => ChangeAsync(place, shown[0], remarks: "Ask Alma Quellinger to hold the dog"));
        Assert.Equal((nameof(ChangePremiseNoteCommand.Remarks), PseudonymScreens.TextWithheldCode), refused.Errors.Select(e => (e.PropertyName, e.ErrorCode)).Single());
        await ChangeAsync(place, shown[0], "Weapons");
        // A note read while the name was shown is not saved after it was hidden.
        await using (var db = CreateDb())
        {
            var note = await db.PremiseNotes.SingleAsync(n => n.Id == id);
            Assert.Equal(("Ask Alma Quellinger to hold the dog", "Weapons"), (note.Remarks, note.CategoryCode));
            await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new ChangePremiseNoteCommand(place, id, "Dog", "Any", note.ContentVersion)));
            await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new RemovePremiseNoteCommand(place, id, "Any", note.ContentVersion)));
        }

        ActWith(Holder);
        var full = (await ReadAsync(place)).Notes.Single();
        Assert.Equal(("Ask Alma Quellinger to hold the dog", incident), (full.Remarks, full.SourceOwnerId));
        await ChangeAsync(place, full, remarks: "Dog in the yard, says Quellinger");
        Assert.Equal("Dog in the yard, says Quellinger", (await ReadAsync(place)).Notes.Single().Remarks);

        // Whoever is not told the name takes the note out of view by the version they were shown.
        ActWith(NonHolder);
        await RemoveAsync(place, (await ReadAsync(place)).Notes.Single(), "No dog now");
        Assert.Empty((await ReadAsync(place)).Notes);
    }

    [Fact]
    public async Task A_protected_name_in_a_note_that_another_agency_shares_is_hidden_from_who_may_not_see_it()
    {
        // The victim is the reading agency's to protect, and it has no note of its own on the place.
        var (place, _) = await ProtectedHomeAsync();
        ActAs(UserB, AgencyB);
        await KindsAsync(AgencyB, ("Dog", "Dog"));
        await SetAsync(AgencyB, ConfigurationKeys.PremiseNotesSharedInJurisdiction, AttachmentSettingValues.On);
        await WriteAsync(place, "Dog", "Ask Alma Quellinger to hold the dog");

        ActAs(UserA, AgencyA);
        ActWith(NonHolder);
        Assert.Equal("Ask [Withheld] to hold the dog", Assert.Single((await ReadAsync(place)).Shared).Remarks);
        ActWith(Holder);
        Assert.Equal("Ask Alma Quellinger to hold the dog", Assert.Single((await ReadAsync(place)).Shared).Remarks);
    }

    /// <summary>An arrest or a citation with nobody protected of its own, on <paramref name="primaryIncident"/> where one is given (an arrest's alone).</summary>
    private async Task<Guid> ArrestOrCitationAsync(string reportType, Guid? primaryIncident = null)
    {
        AggregateRoot report = reportType == InvolvementOwnerTypes.Arrest
            ? new Arrest(JurisdictionId, AgencyA, await CreateNameAsync("Dorvane", "Sam", new DateTime(1985, 2, 3)),
                new DateTime(2026, 11, 2, 10, 0, 0), NextIncidentNumber("AR-"), primaryIncident)
            : new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 11, 2, 10, 0, 0), NextIncidentNumber("CT-"));
        await using var db = CreateDb();
        db.Add(report);
        await db.SaveChangesAsync();
        return report.Id;
    }

    private async Task PutOnAsync(Guid incident, string reportType, Guid report)
    {
        await using var db = CreateDb();
        if (reportType == InvolvementOwnerTypes.Arrest)
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident, report, UserA));
        else
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incident, report, UserA));
        await db.SaveChangesAsync();
    }

    /// <summary>What the only note on the place says of where it was learned.</summary>
    private async Task<(string Type, string? ReportType, Guid? Report)> SourceAsync(Guid place)
    {
        var note = Assert.Single((await ReadAsync(place)).Notes);
        return (note.SourceType, note.SourceOwnerType, note.SourceOwnerId);
    }

    private static readonly (string, string?, Guid?) AReport = (PremiseNoteSources.Report, null, null);

    [Theory]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    [InlineData(InvolvementOwnerTypes.Citation)]
    public async Task An_arrest_or_a_citation_that_leads_to_a_hidden_victims_report_is_not_told_as_the_source(string reportType)
    {
        var (place, incident) = await ProtectedHomeAsync();
        var report = await ArrestOrCitationAsync(reportType);
        await WriteAsync(place, "Dog", null, report, reportType);

        ActWith(NonHolder);
        Assert.Equal((PremiseNoteSources.Report, reportType, report), await SourceAsync(place));
        await PutOnAsync(incident, reportType, report);
        Assert.Equal(AReport, await SourceAsync(place));

        ActWith(Holder);
        Assert.Equal((PremiseNoteSources.Report, reportType, report), await SourceAsync(place));
    }

    /// <summary>
    /// The owner's rulings of 26 December 2026. Nothing on a citation tells its reader of an incident they cannot open, so neither may a source kept back
    /// because of one, whatever closes it to them. An arrest's files do tell whoever may list them that a victim on it has a pseudonym, so there the source
    /// stays "a report", or the arrest would lead from the place to the victim. Whoever can open the incident and may not see the name is told "a report" of
    /// both.
    /// </summary>
    [Theory]
    [InlineData(InvolvementOwnerTypes.Arrest, "sealed")]
    [InlineData(InvolvementOwnerTypes.Arrest, "restricted")]
    [InlineData(InvolvementOwnerTypes.Arrest, "deleted")]
    [InlineData(InvolvementOwnerTypes.Arrest, "out of scope")]
    [InlineData(InvolvementOwnerTypes.Arrest, "no incidents")]
    [InlineData("Arrest's primary incident", "sealed")]
    [InlineData("Arrest's primary incident", "restricted")]
    [InlineData("Arrest's primary incident", "deleted")]
    [InlineData("Arrest's primary incident", "out of scope")]
    [InlineData("Arrest's primary incident", "no incidents")]
    [InlineData(InvolvementOwnerTypes.Citation, "sealed")]
    [InlineData(InvolvementOwnerTypes.Citation, "restricted")]
    [InlineData(InvolvementOwnerTypes.Citation, "deleted")]
    [InlineData(InvolvementOwnerTypes.Citation, "out of scope")]
    [InlineData(InvolvementOwnerTypes.Citation, "no incidents")]
    public async Task An_incident_the_reader_cannot_open_keeps_a_notes_source_back_only_where_the_reports_files_tell_of_it(string tie, string closed)
    {
        var (place, incident) = await ProtectedHomeAsync();
        var isPrimary = tie == "Arrest's primary incident";
        var reportType = isPrimary ? InvolvementOwnerTypes.Arrest : tie;
        var report = await ArrestOrCitationAsync(reportType, isPrimary ? incident : null);
        if (!isPrimary)
            await PutOnAsync(incident, reportType, report);
        await WriteAsync(place, "Dog", null, report, reportType);
        await CloseAsync(incident, closed);

        // Somebody who had no part in the incident, which would open it to them.
        ActAs(Guid.NewGuid(), AgencyA);
        var opens = Permissions.All.Except([Permissions.RecordsPseudonym]).ToHashSet();
        ActWith(opens);
        Assert.Equal(AReport, await SourceAsync(place));

        ActWithout(opens, closed);
        Assert.False(await CanOpenAsync(InvolvementOwnerTypes.Incident, incident));
        var told = (await Send(new GetAttachmentsByOwnerQuery(reportType, report))).NewFilesWithheld;
        Assert.Equal(reportType == InvolvementOwnerTypes.Arrest, told);
        Assert.Equal(told ? AReport : (PremiseNoteSources.Report, reportType, report), await SourceAsync(place));

        // Whoever may not list the files is not told by them either.
        ActWithout(opens.Except([Permissions.RecordsRead]).ToHashSet(), closed);
        Assert.Equal((PremiseNoteSources.Report, reportType, report), await SourceAsync(place));
    }

    [Fact]
    public async Task An_arrest_on_a_closed_incident_that_hides_nobody_is_told_as_the_source()
    {
        var place = await PlaceAsync();
        ActWith(Holder);
        var incident = await CreateIncidentAsync();
        var arrest = await ArrestOrCitationAsync(InvolvementOwnerTypes.Arrest);
        await PutOnAsync(incident, InvolvementOwnerTypes.Arrest, arrest);
        await WriteAsync(place, "Dog", null, arrest, InvolvementOwnerTypes.Arrest);
        await CloseAsync(incident, "restricted");

        ActAs(Guid.NewGuid(), AgencyA);
        ActWithout(Permissions.All.Except([Permissions.RecordsPseudonym]).ToHashSet(), "restricted");
        Assert.False(await CanOpenAsync(InvolvementOwnerTypes.Incident, incident));
        Assert.Equal((PremiseNoteSources.Report, InvolvementOwnerTypes.Arrest, arrest), await SourceAsync(place));
    }

    /// <summary>
    /// A part in a restricted incident opens it, as the permission does: what the reader holds is not the question, but whether they can open it. By a reader
    /// who may not list files, whom an arrest's do not tell of the incident.
    /// </summary>
    [Theory]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    [InlineData(InvolvementOwnerTypes.Citation)]
    public async Task A_restricted_incident_that_the_readers_own_part_opens_still_turns_the_source_into_a_report(string reportType)
    {
        var (place, incident) = await ProtectedHomeAsync();
        var report = await ArrestOrCitationAsync(reportType);
        await PutOnAsync(incident, reportType, report);
        await WriteAsync(place, "Dog", null, report, reportType);
        await CloseAsync(incident, "restricted");
        var investigator = Guid.NewGuid();
        ActAs(investigator, AgencyA);
        ActWithout(Permissions.All.Except([Permissions.RecordsPseudonym, Permissions.RecordsRead]).ToHashSet(), "restricted");
        Assert.Equal((PremiseNoteSources.Report, reportType, report), await SourceAsync(place));

        await using (var db = CreateDb())
        {
            db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incident, investigator,
                RecordAccessReason.Investigator, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        Assert.True(await CanOpenAsync(InvolvementOwnerTypes.Incident, incident));
        Assert.Equal(AReport, await SourceAsync(place));
    }

    /// <summary>What closes an incident to whoever lacks what <see cref="ActWithout"/> takes away.</summary>
    private async Task CloseAsync(Guid incident, string closed)
    {
        await using var db = CreateDb();
        switch (closed)
        {
            case "sealed":
                await SealAsync(RestrictableRecordTypes.Incident, incident);
                break;
            case "restricted":
                db.Set<RestrictedRecord>().Add(new RestrictedRecord(incident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Juvenile, DateTime.UtcNow));
                await db.SaveChangesAsync();
                break;
            case "deleted":
                // Only a draft can be deleted.
                await db.Incidents.Where(i => i.Id == incident).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, RecordStatus.Draft));
                await Send(new SoftDeleteIncidentCommand(incident));
                break;
        }
    }

    private void ActWithout(IReadOnlySet<string> permissions, string closed)
    {
        var scopes = new Dictionary<string, PermissionScope>();
        if (closed == "out of scope")
            scopes[Permissions.IncidentRead] = PermissionScope.Own;
        ActWith(permissions.Except(closed switch
        {
            "sealed" => [Permissions.RestrictedSealed],
            "restricted" => [Permissions.RestrictedJuvenile],
            "deleted" => [Permissions.IncidentDelete],
            "no incidents" => [Permissions.IncidentRead],
            _ => Array.Empty<string>(),
        }).ToHashSet(), scopes);
    }

    private async Task<bool> CanOpenAsync(string ownerType, Guid id)
    {
        await using var db = CreateDb();
        return await AgencyRecordAccess.CanAccessOwnerAsync(db, ownerType, id, CancellationToken.None);
    }

    [Theory]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    [InlineData(InvolvementOwnerTypes.Citation)]
    public async Task Of_two_incidents_the_one_the_reader_can_open_decides_what_is_told_of_the_source(string reportType)
    {
        var (place, closed) = await ProtectedHomeAsync();
        var open = await CreateIncidentAsync();
        var report = await ArrestOrCitationAsync(reportType);
        await PutOnAsync(closed, reportType, report);
        await PutOnAsync(open, reportType, report);
        await WriteAsync(place, "Dog", null, report, reportType);
        await CloseAsync(closed, "restricted");
        var reader = Guid.NewGuid();
        // Without the arrest's files, which would tell them of the closed one.
        var permissions = Permissions.All.Except([Permissions.RecordsPseudonym, Permissions.RecordsRead]).ToHashSet();

        // One they can open that hides nobody, beside one closed to them that does.
        ActAs(reader, AgencyA);
        ActWithout(permissions, "restricted");
        Assert.True(await CanOpenAsync(InvolvementOwnerTypes.Incident, open));
        Assert.Equal((PremiseNoteSources.Report, reportType, report), await SourceAsync(place));

        // The one they can open hides somebody too: it is told as a report, as if the other were not there.
        ActAs(UserA, AgencyA);
        ActWith(Holder);
        await ProtectAsync(open, await CreateNameAsync("Marblewick", "Ines", new DateTime(1979, 4, 2)), "C.D.");
        ActAs(reader, AgencyA);
        ActWithout(permissions, "restricted");
        Assert.Equal(AReport, await SourceAsync(place));
    }

    [Fact]
    public async Task A_deleted_report_that_hides_a_victim_is_not_told_as_the_source_to_who_may_still_open_it()
    {
        var (place, incident) = await ProtectedHomeAsync();
        await WriteAsync(place, "Dog", null, incident);
        await CloseAsync(incident, "deleted");

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Permissions.All.Except([Permissions.RecordsPseudonym]).ToHashSet());
        Assert.True(await CanOpenAsync(InvolvementOwnerTypes.Incident, incident));
        Assert.Equal(AReport, await SourceAsync(place));
        ActWith(Permissions.All.ToHashSet());
        Assert.Equal((PremiseNoteSources.Report, InvolvementOwnerTypes.Incident, incident), await SourceAsync(place));
    }

    [Fact]
    public async Task The_audit_log_keeps_what_a_note_said_and_tells_it_to_who_may_know_the_protected()
    {
        var place = await PlaceAsync();
        ActWith(Holder);
        var id = await WriteAsync(place, "AccessCode", "Side door 4417");
        await ChangeAsync(place, Assert.Single((await ReadAsync(place)).Notes), remarks: "Side door 9021");
        await ChangeAsync(place, Assert.Single((await ReadAsync(place)).Notes));
        await RemoveAsync(place, Assert.Single((await ReadAsync(place)).Notes), "The lock was changed");

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.RecordType == "PremiseNote").OrderBy(r => r.OccurredOnUtc).ToListAsync();
        Assert.Equal(["Written", "Changed", "Reviewed", "Removed"], rows.Select(r => r.ActionType));
        Assert.All(rows, r => Assert.Equal((id, AgencyA), (r.AggregateId, r.AgencyId)));
        Assert.All(rows, r => Assert.Contains(place.ToString(), r.Payload, StringComparison.OrdinalIgnoreCase));
        // What officers were told of the place, step by step; never in a message.
        Assert.Contains("Side door 4417", rows[0].Payload);
        Assert.Contains("Side door 9021", rows[1].Payload);
        Assert.All(rows, r => Assert.DoesNotContain("Side door", r.Message));
        Assert.Contains("The lock was changed", rows[3].Message);
        // A request's own row says that remarks were given and not what they were.
        var requests = await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.RecordType != "PremiseNote").Select(r => r.Payload + r.Message).ToListAsync();
        Assert.DoesNotContain(requests, r => r.Contains("Side door", StringComparison.Ordinal) || r.Contains("lock was changed", StringComparison.Ordinal));

        Assert.Equal(4, (await db.AuditLogReadModels.IgnoreQueryFilters().Where(AuditLogNameRows.AboutAName(db)).ToListAsync()).Count(r => r.RecordType == "PremiseNote"));
    }
}
