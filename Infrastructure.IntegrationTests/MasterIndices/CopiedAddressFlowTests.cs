using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.Printing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;
using Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestsByJurisdiction;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;
using Modules.Records.Application.Citations.Queries.GetCitationsByIncident;
using Modules.Records.Application.Citations.Queries.GetCitationsByJurisdiction;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Roadmap 1.12 and 1.27 through the real pipeline: the address that an arrest and a citation copied with their person, where that address is the home of
/// somebody protected on another report and is called after them (<see cref="CopiedAddressWords"/>): who is shown the name, on the screens and on prints, and
/// that a save by somebody who is not shown it loses nothing. The places' own screens are <see cref="PlaceWordsFlowTests"/>'.
/// </summary>
public sealed class CopiedAddressFlowTests : MasterIndexHarness
{
    private const string Arrest = nameof(Arrest), Citation = nameof(Citation);
    private const string Surname = "Quellinger";
    private const string Recorded = "Quellinger residence, 4512 Harborview Ln, Plano, TX 75074";
    private const string Shown = "4512 Harborview Ln, Plano, TX 75074";
    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    private readonly CapturingAuditWriter _audit = new();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private Guid _home, _victim, _pseudonym, _involvement, _incident;

    /// <summary>Alma Quellinger, a victim with a pseudonym on her own report, and her home, which is called after her.</summary>
    private async Task ProtectedHomeAsync(string address = Recorded, bool recorded = true)
    {
        ActWith(Holder);
        _home = await PlaceAsync(new CreateLocationCommand("Harborview Ln", "Plano", "4512", Zip: "75074", Kind: LocationKinds.Address,
            PlaceNames: ["Quellinger residence", "The blue house"], Address: address));
        _victim = await PersonAsync(Surname, "Alma", _home);
        await ReportsAsync(recorded);
    }

    /// <summary>The report that she is the victim on.</summary>
    private async Task ReportsAsync(bool recorded = true)
    {
        var protecting = await CreateIncidentAsync(open: true, NextIncidentNumber("26-CAP"));
        _involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, protecting, _victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        // A report that has nothing to do with hers, for the arrest and the citation.
        _incident = await CreateIncidentAsync(open: true, NextIncidentNumber("26-CAO"));
        if (recorded)
            await ProtectAsync();
    }

    private async Task ProtectAsync() => _pseudonym =
        await Send(new RecordVictimPseudonymCommand(_involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

    private async Task<Guid> PlaceAsync(CreateLocationCommand command)
    {
        var number = await Send(command);
        await using var db = CreateDb();
        return await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync();
    }

    private async Task<Guid> PersonAsync(string last, string first, Guid home)
    {
        var person = await CreateNameAsync(last, first, new DateTime(1985, 6, 1));
        await Send(new AcquireNameLockCommand(person));
        await Send(new SaveNameAddressCommand(person, null, home, null, null, null));
        await Send(new ReleaseNameLockCommand(person));
        // The address that a new arrest or citation copies.
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == person).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, home));
        return person;
    }

    /// <summary>An arrest of, or a citation to, somebody who lives there, on the report that is not hers.</summary>
    private async Task<Guid> RecordAsync(string type, Guid person, Guid? at = null)
    {
        long incident;
        await using (var db = CreateDb())
            incident = await db.Incidents.Where(i => i.Id == _incident).Select(i => i.RecordNumber).SingleAsync();
        var number = type == Arrest
            ? await Send(new CreateArrestCommand(person, TestAgencyTime.Now.AddHours(-30), [incident], NextIncidentNumber("AR-"), LocationId: at))
            : await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-30), [incident], NextIncidentNumber("CT-"), DefendantNameId: person));
        await using (var db = CreateDb())
            return type == Arrest
                ? await db.Arrests.Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync()
                : await db.Citations.Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
    }

    private async Task<Guid> LodgersAsync(string type) => await RecordAsync(type, await PersonAsync("Marblewick", "Rhea", _home));

    private sealed record Opened(NameSnapshotDto Copy, Guid Version, Guid Person, DateTime At, string Number, long RecordNumber);

    /// <summary>The record as the caller's page has it.</summary>
    private async Task<Opened> OpenAsync(string type, Guid id)
    {
        if (type == Arrest)
        {
            var a = (await Send(new GetArrestByIdQuery(id)))!;
            return new(a.AtTimeOfName!, a.Version, a.NameId!.Value, a.ArrestedAt, a.ArrestNum!, a.RecordNumber);
        }
        var c = (await Send(new GetCitationByIdQuery(id)))!;
        return new(c.AtTimeOfName!, c.Version, c.DefendantNameId!.Value, c.IssueDate, c.CitationNum, c.RecordNumber);
    }

    /// <summary>What a page sends of the copy when it is saved.</summary>
    private static NameSnapshotInput Back(NameSnapshotDto s) => new(s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName, DateOfBirth: s.DateOfBirth,
        PrimaryAddress: s.PrimaryAddress, SecondaryAddress: s.SecondaryAddress);

    private static NameSnapshotInput With(Opened page, string? address) =>
        Back(page.Copy) with { PrimaryAddress = page.Copy.PrimaryAddress! with { Address = address } };

    private Task SaveAsync(string type, Guid id, Opened page, NameSnapshotInput sent) => type == Arrest
        ? Send(new SaveArrestPageCommand(id, page.Person, page.At, null, page.Number, AtTimeOfName: sent, ExpectedVersion: page.Version))
        : Send(new SaveCitationPageCommand(id, page.Person, "Speeding", page.At, null, page.Number, AtTimeOfName: sent, ExpectedVersion: page.Version));

    /// <summary>What is recorded, whoever acts.</summary>
    private async Task<(Guid? Location, string? Address)> StoredAsync(string type, Guid id)
    {
        await using var db = CreateDb();
        if (type == Arrest)
        {
            var a = await db.ArrestNameSnapshots.AsNoTracking().SingleAsync(s => s.ArrestId == id);
            return (a.PrimaryLocationId, a.PrimaryLocationAddress);
        }
        var c = await db.CitationNameSnapshots.AsNoTracking().SingleAsync(s => s.CitationId == id);
        return (c.PrimaryLocationId, c.PrimaryLocationAddress);
    }

    private static string Json(object? answer) => JsonSerializer.Serialize(answer, answer?.GetType() ?? typeof(object));

    private IReadOnlyList<Func<Task<string>>> Screens(string type, Guid id, long number) => type == Arrest
        ?
        [
            async () => Json(await Send(new GetArrestByIdQuery(id))), async () => Json(await Send(new GetArrestByRecordNumberQuery(number))),
            async () => Json(await Send(new GetArrestsPageQuery())), async () => Json(await Send(new GetArrestsByJurisdictionQuery())),
            async () => Json(await Send(new GetArrestsByIncidentQuery(_incident))),
        ]
        :
        [
            async () => Json(await Send(new GetCitationByIdQuery(id))), async () => Json(await Send(new GetCitationByRecordNumberQuery(number))),
            async () => Json(await Send(new GetCitationsPageQuery())), async () => Json(await Send(new GetCitationsByJurisdictionQuery())),
            async () => Json(await Send(new GetCitationsByIncidentQuery(_incident))),
        ];

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task Every_answer_leaves_her_name_out_of_somebody_elses_address_and_a_holder_who_sees_it_is_recorded(string type)
    {
        await ProtectedHomeAsync();
        var id = await LodgersAsync(type);
        Assert.Equal((_home, Recorded), await StoredAsync(type, id));
        // Not as the holder: the same view a moment later is one row.
        ActWith(NonHolder);
        var number = (await OpenAsync(type, id)).RecordNumber;
        var hers = AuditSubject.ById(AuditSubjects.VictimPseudonym, _pseudonym);

        foreach (var screen in Screens(type, id, number))
        {
            ActWith(NonHolder);
            _audit.Clear();
            var shown = await screen();
            Assert.DoesNotContain(Surname, shown, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(Shown, shown);
            Assert.Contains("Marblewick", shown);
            Assert.DoesNotContain(PseudonymText.Withheld, shown);
            Assert.DoesNotContain(_audit.Entries, e => e.Subjects.Contains(hers));

            ActWith(Holder);
            _audit.Clear();
            Assert.Contains(Recorded, await screen());
            Assert.Contains(_audit.Entries, e => e.Subjects.Contains(hers));
        }
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task The_person_a_copy_is_of_keeps_their_own_name_and_only_the_places_is_left_out(string type)
    {
        await ProtectedHomeAsync();
        // Her brother, who has her surname and lives with her, and herself.
        var records = new[] { await RecordAsync(type, await PersonAsync(Surname, "Bram", _home)), await RecordAsync(type, _victim) };
        ActWith(NonHolder);
        foreach (var id in records)
        {
            var copy = (await OpenAsync(type, id)).Copy;
            Assert.Equal(Surname, copy.LastOrBusinessName, ignoreCase: true);
            Assert.Equal(Shown, copy.PrimaryAddress!.Address);
        }
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task Whoever_was_not_shown_the_name_can_save_the_record_and_it_stays(string type)
    {
        await ProtectedHomeAsync();
        var id = await LodgersAsync(type);
        ActWith(NonHolder);

        // As it was shown, with another thing changed.
        var page = await OpenAsync(type, id);
        Assert.Equal(Shown, page.Copy.PrimaryAddress!.Address);
        await SaveAsync(type, id, page, Back(page.Copy) with { MiddleName = "Ann" });
        Assert.Equal((_home, Recorded), await StoredAsync(type, id));
        Assert.Equal("Ann", (await OpenAsync(type, id)).Copy.MiddleName);

        // Corrected: the name stays in front, once, also where it is typed.
        page = await OpenAsync(type, id);
        await SaveAsync(type, id, page, With(page, "4512 Harborview Ln, Plano, TX 75075"));
        Assert.Equal((_home, "Quellinger residence, 4512 Harborview Ln, Plano, TX 75075"), await StoredAsync(type, id));
        page = await OpenAsync(type, id);
        await SaveAsync(type, id, page, With(page, "quellinger residence, 4512 Harborview Ln, Plano"));
        Assert.Equal((_home, "Quellinger residence, 4512 Harborview Ln, Plano"), await StoredAsync(type, id));

        // Another street typed over it is not her home, whatever location the page still sends with it.
        page = await OpenAsync(type, id);
        await SaveAsync(type, id, page, With(page, "77 Oak St, Allen"));
        Assert.Equal((_home, "77 Oak St, Allen"), await StoredAsync(type, id));
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task Another_location_is_another_address_and_none_takes_it_away(string type)
    {
        await ProtectedHomeAsync();
        var id = await LodgersAsync(type);
        var diner = await PlaceAsync(new CreateLocationCommand("Oak St", "Plano", "77", Kind: LocationKinds.Address, PlaceNames: ["Rose Diner"]));
        ActWith(NonHolder);

        var page = await OpenAsync(type, id);
        await SaveAsync(type, id, page, Back(page.Copy) with { PrimaryAddress = new(diner, null, "Rose Diner, 77 Oak St, Plano") });
        Assert.Equal((diner, "Rose Diner, 77 Oak St, Plano"), await StoredAsync(type, id));

        page = await OpenAsync(type, id);
        await SaveAsync(type, id, page, Back(page.Copy) with { PrimaryAddress = null });
        Assert.Equal(((Guid?)null, (string?)null), await StoredAsync(type, id));
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task A_text_with_her_name_replaced_comes_back_as_shown_or_is_refused(string type)
    {
        const string typed = "4512 Harborview Ln, behind the Quellinger barn, Plano";
        await ProtectedHomeAsync(typed);
        var id = await LodgersAsync(type);
        var recorded = (await StoredAsync(type, id)).Address!;
        Assert.EndsWith(typed, recorded);
        ActWith(NonHolder);

        var page = await OpenAsync(type, id);
        Assert.Equal($"4512 Harborview Ln, behind the {PseudonymText.Withheld} barn, Plano", page.Copy.PrimaryAddress!.Address);
        await SaveAsync(type, id, page, Back(page.Copy));
        Assert.Equal((_home, recorded), await StoredAsync(type, id));

        page = await OpenAsync(type, id);
        var refused = await Assert.ThrowsAsync<ValidationException>(() =>
            SaveAsync(type, id, page, With(page, $"4512 Harborview Ln, beside the {PseudonymText.Withheld} barn, Plano")));
        Assert.Equal("AtTimeOfName.PrimaryAddress.Address", Assert.Single(refused.Errors).PropertyName);
        Assert.Equal((_home, recorded), await StoredAsync(type, id));
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task A_page_opened_before_the_name_was_hidden_or_shown_again_is_refused_as_stale(string type)
    {
        await ProtectedHomeAsync(recorded: false);
        var id = await LodgersAsync(type);
        ActWith(NonHolder);
        var before = await OpenAsync(type, id);
        Assert.Equal(Recorded, before.Copy.PrimaryAddress!.Address);

        ActWith(Holder);
        await ProtectAsync();
        ActWith(NonHolder);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => SaveAsync(type, id, before, With(before, "The brown house, 4512 Harborview Ln, Plano")));
        var hidden = await OpenAsync(type, id);
        Assert.NotEqual(before.Version, hidden.Version);

        ActWith(Holder);
        Guid version;
        await using (var db = CreateDb())
            version = await db.VictimPseudonyms.Where(p => p.Id == _pseudonym).Select(p => p.ContentVersion).SingleAsync();
        await Send(new WithdrawVictimPseudonymCommand(_pseudonym, version, "Entered by mistake"));
        ActWith(NonHolder);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => SaveAsync(type, id, hidden, Back(hidden.Copy)));
        Assert.Equal((_home, Recorded), await StoredAsync(type, id));
        await SaveAsync(type, id, await OpenAsync(type, id), Back((await OpenAsync(type, id)).Copy));
    }

    /// <summary>An address that was typed says no location: what it hides is told by what it says, not by whose copy it is.</summary>
    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task An_address_with_no_location_hides_her_name_whoever_it_is_of(string type)
    {
        await ProtectedHomeAsync();
        var id = await LodgersAsync(type);
        var other = await CreateNameAsync("Oakes", "Dana", new DateTime(1979, 6, 1));
        ActWith(Holder);
        var page = await OpenAsync(type, id);
        await SaveAsync(type, id, page, Back(page.Copy) with { PrimaryAddress = new(null, null, Recorded) });
        ActWith(NonHolder);

        // Somebody else's record from now on, in one save with the address as it was shown.
        page = await OpenAsync(type, id);
        Assert.Equal(new NameSnapshotAddressDto(null, null, Shown), page.Copy.PrimaryAddress);
        await SaveAsync(type, id, page with { Person = other }, Back(page.Copy));
        Assert.Equal(((Guid?)null, Recorded), await StoredAsync(type, id));
        page = await OpenAsync(type, id);
        Assert.Equal((other, Shown), (page.Person, page.Copy.PrimaryAddress!.Address));
        if (type == Arrest)
            return;

        // Nobody's: the defendant is taken off, and the stop made of the citation copies its address.
        await Send(new SaveCitationPageCommand(id, null, "Speeding", page.At, null, page.Number, ExpectedVersion: page.Version));
        var citation = (await Send(new GetCitationByIdQuery(id)))!;
        Assert.Equal((null, Shown), (citation.DefendantNameId, citation.AtTimeOfName!.PrimaryAddress!.Address));
        Assert.Equal(((Guid?)null, Recorded), await StoredAsync(type, id));
        await using (var db = CreateDb())
            await db.Citations.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.FromMotorVehicleStop, true));
        var stop = await Send(new RecordStopContactCommand(Citation, id, new() { LocationId = _home, StopData = new() { Result = "Citation" } }));
        Assert.Equal(Shown, Assert.Single((await Send(new GetFieldContactByIdQuery(stop.Contact.Id)))!.Persons).Snapshot!.Address);
    }

    /// <summary>The page keeps the location beside an address that is typed over with another: the name of that other place is hidden as well.</summary>
    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task An_address_typed_over_with_her_home_hides_her_name_whatever_location_is_beside_it(string type)
    {
        await ProtectedHomeAsync();
        var elm = await PlaceAsync(new CreateLocationCommand("Elm St", "Plano", "12", Kind: LocationKinds.Address));
        var id = await RecordAsync(type, await PersonAsync("Marblewick", "Rhea", elm));
        ActWith(NonHolder);
        var page = await OpenAsync(type, id);
        Assert.Equal((elm, "12 Elm St, Plano"), (page.Copy.PrimaryAddress!.LocationId, page.Copy.PrimaryAddress.Address));

        foreach (var typed in new[] { Recorded, "Quellinger residence, Plano, TX 75074" })
        {
            await SaveAsync(type, id, page, With(page, typed));
            Assert.Equal((elm, typed), await StoredAsync(type, id));
            var shown = await OpenAsync(type, id);
            Assert.Equal((elm, typed == Recorded ? Shown : "Plano, TX 75074"), (shown.Copy.PrimaryAddress!.LocationId, shown.Copy.PrimaryAddress.Address));
            // And what comes back as shown takes nothing away.
            await SaveAsync(type, id, shown, Back(shown.Copy) with { MiddleName = typed == Recorded ? "Ann" : "Bea" });
            Assert.Equal((elm, typed), await StoredAsync(type, id));
            page = await OpenAsync(type, id);
        }
        ActWith(Holder);
        Assert.Equal("Quellinger residence, Plano, TX 75074", (await OpenAsync(type, id)).Copy.PrimaryAddress!.Address);
    }

    /// <summary>The older save of a citation's details takes no version, so it takes a copy as it comes back alone.</summary>
    [Fact]
    public async Task The_older_save_of_a_citation_keeps_the_name_too()
    {
        await ProtectedHomeAsync();
        var id = await LodgersAsync(Citation);
        ActWith(NonHolder);
        var page = await OpenAsync(Citation, id);
        await Send(new UpdateCitationDetailsCommand(id, page.Person, "Speeding", page.At, null, page.Number, AtTimeOfName: Back(page.Copy)));
        Assert.Equal((_home, Recorded), await StoredAsync(Citation, id));
    }

    [Fact]
    public async Task A_print_of_a_report_that_is_not_hers_leaves_her_name_out_for_whoever_does_not_see_it_on_screen()
    {
        await ProtectedHomeAsync();
        var lodger = await PersonAsync("Marblewick", "Rhea", _home);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, _incident, lodger, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        // Where both happened: a place that is hers too, and that a print calls by its name.
        var farm = await PlaceAsync(new CreateLocationCommand("", "Allen", Kind: LocationKinds.NamedPlace, PlaceNames: ["Quellinger farm", "The old mill"]));
        await Send(new AcquireNameLockCommand(_victim));
        await Send(new SaveNameAddressCommand(_victim, null, farm, null, null, null));
        await Send(new ReleaseNameLockCommand(_victim));
        var arrest = await RecordAsync(Arrest, lodger, farm);
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == _incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, farm));
            await db.IncidentReadModels.Where(i => i.Id == _incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, farm));
        }
        async Task<string[]> PrintsAsync() =>
        [
            string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintIncidentReportCommand(_incident)))),
            string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintArrestReportCommand(arrest)))),
        ];

        ActWith(NonHolder);
        Assert.All(await PrintsAsync(), text =>
        {
            Assert.DoesNotContain(Surname, text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("The old mill, Allen", text);
            Assert.Contains("Marblewick", text, StringComparison.OrdinalIgnoreCase);
        });
        // The witness's address, on the incident's.
        Assert.Contains(Shown, (await PrintsAsync())[0]);
        var hers = AuditSubject.ById(AuditSubjects.VictimPseudonym, _pseudonym);
        Assert.DoesNotContain(_audit.Entries.TakeLast(4), e => e.Subjects.Contains(hers));

        ActWith(Holder);
        _audit.Clear();
        var prints = await PrintsAsync();
        Assert.All(prints, text => Assert.Contains("Quellinger farm, Allen", text));
        Assert.Contains(Recorded, prints[0]);
        Assert.All(_audit.Entries.Where(e => e.EventType.StartsWith("Print", StringComparison.Ordinal)), e => Assert.Contains(hers, e.Subjects));
    }

    /// <summary>
    /// A place called after two people, of whom whoever prints may know only the one that their own report protects: the other's name is left out, and the next, which is
    /// then printed first, is given by the pseudonym as the first would have been.
    /// </summary>
    [Fact]
    public async Task A_place_whose_next_name_is_of_the_reports_own_victim_is_printed_by_the_pseudonym()
    {
        await ProtectedHomeAsync();
        var mill = await PlaceAsync(new CreateLocationCommand("", "Allen", Kind: LocationKinds.NamedPlace, PlaceNames: ["Quellinger farm", "Marblewick mill"]));
        await Send(new AcquireNameLockCommand(_victim));
        await Send(new SaveNameAddressCommand(_victim, null, mill, null, null, null));
        await Send(new ReleaseNameLockCommand(_victim));
        ActAs(UserB, AgencyA);
        var own = await CreateIncidentAsync(open: true, NextIncidentNumber("26-CAN"));
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == own).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, mill));
            await db.IncidentReadModels.Where(i => i.Id == own).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, mill));
        }
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, own, await CreateNameAsync("Marblewick", "Rhea", new DateTime(1990, 6, 1)),
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "C.D.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

        ActWith(Holder, new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own });
        var text = string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintIncidentReportCommand(own))));

        Assert.Contains("[C.D.] mill, Allen", text);
        Assert.DoesNotContain("Marblewick", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Surname, text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Somebody else lives now where she did, and the place is still called after the name she had then (roadmap 1.29, D17).</summary>
    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task A_home_she_left_that_is_called_after_a_name_she_had_is_left_out_of_somebody_elses_address(string type)
    {
        const string recorded = "Formerlast residence, 4512 Harborview Ln, Plano, TX 75074";
        ActWith(Holder);
        _home = await PlaceAsync(new CreateLocationCommand("Harborview Ln", "Plano", "4512", Zip: "75074", Kind: LocationKinds.Address,
            PlaceNames: ["Formerlast residence"], Address: recorded));
        _victim = await CreateNameAsync("Formerlast", "Alma", new DateTime(1985, 6, 1));
        await EditNameAsync(_victim, c => c with { PrimaryLocationId = _home });
        await EditNameAsync(_victim, c => c with { LastOrBusinessName = Surname, PrimaryLocationId = null });
        await ReportsAsync();
        var id = await LodgersAsync(type);

        Assert.Equal(recorded, (await OpenAsync(type, id)).Copy.PrimaryAddress!.Address);
        ActWith(NonHolder);
        Assert.Equal(Shown, (await OpenAsync(type, id)).Copy.PrimaryAddress!.Address);
    }

    /// <summary>A known limit: the Texas citation form is filled as recorded, its place as its defendant's address, whoever prints it.</summary>
    [Fact]
    public async Task The_citation_form_is_filled_as_recorded()
    {
        await ProtectedHomeAsync();
        var id = await LodgersAsync(Citation);
        ActWith(NonHolder);
        var number = (await OpenAsync(Citation, id)).RecordNumber;
        Assert.Equal(Recorded, (await Send(GetCitationByRecordNumberQuery.ForCitationForm(number)))!.AtTimeOfName!.PrimaryAddress!.Address);
    }
}
