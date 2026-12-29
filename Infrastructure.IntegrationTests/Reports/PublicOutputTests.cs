using Modules.Records.Application.Incidents.FamilyViolence;
using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// Outside the agency (roadmap 1.21 PR 9, <c>Documents/specs/1.21-reports.md</c>, D37 to D43) through the real pipeline on
/// SQLite, over real records whose facts the projector writes: the media blotter's allow-list, masking and every exclusion of
/// D39; prepare, then issue by a second person, with the stored copy, its records and the output log; and public statistics,
/// counted as the NIBRS submission counts them, with agency-only offenses out of areas and small numbers suppressed across
/// issues. The audit rows are checked over HTTP in <c>PublicOutputApiTests</c>.
/// </summary>
public sealed class PublicOutputTests : MasterIndexHarness
{
    private static readonly TimeZoneInfo Zone = AgencyTimeZone.FromConfigValue(null);
    private static readonly Guid UserC = Guid.NewGuid();

    // ---------------------------------------------------------------------------------------------
    // The media blotter (D38, D39, D42)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_blotter_prints_only_its_allow_list_with_locations_masked_and_names_no_one()
    {
        var main = await LocationAsync("1234", "Main", "78701");
        var maple = await LocationAsync("4521", "Maple", "78702");
        var burglary = await IncidentAsync("26-100001", main, ("220", Plain()));
        var suspect = await CreateNameAsync("SMITHERS", "WAYLON", new DateTime(1980, 1, 1));
        await LinkAsync(burglary, suspect, "Suspect");
        await OpenAsync(burglary);
        var assault = await IncidentAsync("26-100002", maple, ("13A", Plain(weapon: "20")));
        await OpenAsync(assault);
        var buildingBurglary = await ChargeAsync("22990001", "BURGLARY OF BUILDING", "220", OffenseLevel.StateJailFelony);
        var aggravated = await ChargeAsync("13150005", "AGG ASSAULT W/DEADLY WEAPON", "13A", OffenseLevel.SecondDegreeFelony);
        var arrested = await CreateNameAsync("BOUVIER", "JACQUELINE", new DateTime(1975, 5, 5));
        var arrestOnBurglary = await ArrestAsync(arrested, "AR-1", main, [buildingBurglary], burglary);
        var unlinkedAssault = await ArrestAsync(await CreateNameAsync("GUMBLE", "BARNEY", new DateTime(1970, 1, 1)), "AR-2", maple, [aggravated]);

        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(burglary));

        Assert.Equal(0, blotter.LeftOut);
        Assert.Equal(0, blotter.Held);
        var burglaryRow = Row(blotter, burglary);
        Assert.Equal(BlotterTreatment.Full, burglaryRow.Treatment);
        Assert.Equal("26-100001", burglaryRow.Printed.Number);
        Assert.Equal("Burglary/Breaking & Entering", burglaryRow.Printed.What);
        Assert.Equal("1200 block of Main", burglaryRow.Printed.Where);
        Assert.Equal("Open", burglaryRow.Printed.Status);
        Assert.Contains("between 22:00 and 23:00", burglaryRow.Printed.When);
        // A crime against a person prints its area only (D38).
        var assaultRow = Row(blotter, assault);
        Assert.Equal("ZIP code 78702", assaultRow.Printed.Where);
        Assert.Equal("Aggravated Assault", assaultRow.Printed.What);
        // An arrest for a property charge prints the charge by its NIBRS offense name (the owner's ruling of 6 December), its
        // masked location and the incident it is linked to; an assault arrest prints no location, since an assault's is often
        // the victim's home (and, since the owner's ruling of 4 December, the agency's neutral label for its charge).
        var arrestRow = Row(blotter, arrestOnBurglary);
        Assert.Equal(BlotterTreatment.Full, arrestRow.Treatment);
        Assert.Equal($"Burglary/Breaking & Entering, {OffenseLevel.StateJailFelony.Label()}", arrestRow.Printed.What);
        Assert.Equal("1200 block of Main", arrestRow.Printed.Where);
        Assert.Equal("26-100001", arrestRow.Printed.LinkedIncident);
        Assert.Null(arrestRow.Printed.Number);
        var assaultArrest = Row(blotter, unlinkedAssault);
        Assert.Null(assaultArrest.Printed.Where);
        Assert.Null(assaultArrest.Printed.LinkedIncident);

        // Nothing outside the allow-list reaches a row: no name, no street number, no date of birth.
        var printed = PrintedText(blotter);
        foreach (var never in new[] { "SMITHERS", "WAYLON", "BOUVIER", "GUMBLE", "1234", "4521", "1980", "1975", "BURGLARY OF BUILDING" })
            Assert.DoesNotContain(never, printed);
        Assert.Equal(4, blotter.Entries);
    }

    [Fact]
    public async Task A_juvenile_or_sensitive_record_is_left_out_and_counted_for_the_preparer_only()
    {
        var plain = await IncidentAsync("26-200001", null, ("220", Plain()));
        await OpenAsync(plain);
        var juvenile = await IncidentAsync("26-200002", null, ("220", Plain()));
        await LinkAsync(juvenile, await CreateNameAsync("YOUNG", "SAM", DateTime.UtcNow.Date.AddYears(-14)), "Suspect");
        await OpenAsync(juvenile);
        var sensitive = await IncidentAsync("26-200003", null, ("220", Plain()));
        await OpenAsync(sensitive);
        await RestrictAsync(sensitive, RestrictableRecordTypes.Incident, RecordRestrictions.Sensitive);
        // A juvenile arrestee by the name's date of birth, on an arrest linked to no incident.
        var youngArrest = await ArrestAsync(await CreateNameAsync("YOUNGER", "PAT", DateTime.UtcNow.Date.AddYears(-15)), "AR-J", null,
            [await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor)]);

        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(plain));

        Assert.Equal(3, blotter.LeftOut);
        Assert.Equal([plain], blotter.Rows.Select(r => r.RecordId));
        Assert.DoesNotContain(blotter.GetAuditSubjects(), s => s.RecordId == juvenile || s.RecordId == sensitive || s.RecordId == youngArrest);
    }

    [Fact]
    public async Task Sealed_internal_and_unclassified_records_never_enter_and_are_not_counted_as_left_out()
    {
        var plain = await IncidentAsync("26-300001", null, ("220", Plain()));
        await OpenAsync(plain);
        var sealedOne = await IncidentAsync("26-300002", null, ("220", Plain()));
        await OpenAsync(sealedOne);
        var internalOne = await IncidentAsync("26-300003", null, ("220", Plain()));
        await OpenAsync(internalOne);
        var later = await IncidentAsync("26-300004", null, ("220", Plain()));
        await OpenAsync(later);
        await RestrictAsync(sealedOne, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed);
        await RestrictAsync(internalOne, RestrictableRecordTypes.Incident, RecordRestrictions.Internal);
        var held = await IncidentAsync("26-300005", null, ("220", Plain()));
        await OpenAsync(held);
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Incident, held); // roadmap 1.20, D29
        await RestrictAsync(later, RestrictableRecordTypes.Incident, (RecordRestrictions)(1 << 20)); // a mark 3.3 has not classified
        var nondisclosed = await IncidentAsync("26-300006", null, ("220", Plain()));
        await OpenAsync(nondisclosed);
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, nondisclosed); // 3.3 D15: everybody inside reads it, and it is not public

        // The preparer authored them, so their grants let the preparer open them: the public rules drop them anyway.
        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(plain));

        Assert.Equal([plain], blotter.Rows.Select(r => r.RecordId));
        Assert.Equal(0, blotter.LeftOut);
    }

    /// <summary>
    /// 3.3 D15: an arrest under an order of nondisclosure leaves the blotter without a word, and its report stays; an arrest on a
    /// report under one goes with the report. A blotter prepared before the order is not issued with what the order restricts.
    /// </summary>
    [Fact]
    public async Task An_arrest_under_an_order_of_nondisclosure_is_dropped_and_a_blotter_prepared_before_the_order_is_not_issued()
    {
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        async Task<Guid> Arrested(string number, Guid? incident) =>
            await ArrestAsync(await CreateNameAsync("ARRESTED", number, new DateTime(1980, 1, 1)), number, null, [theft], incident);
        var incident = await IncidentAsync("26-320001", null, ("220", Plain()));
        await OpenAsync(incident);
        var restricted = await Arrested("AR-N1", incident);
        var other = await Arrested("AR-N2", incident);
        var restrictedReport = await IncidentAsync("26-320002", null, ("220", Plain()));
        await OpenAsync(restrictedReport);
        var onRestrictedReport = await Arrested("AR-N3", restrictedReport);
        var prepared = await PrepareBlotterAsync(await ApprovedDateAsync(incident));
        Guid[] all = [incident, restricted, other, restrictedReport, onRestrictedReport];
        Assert.Equal(all.Order(), prepared.Rows.Select(r => r.RecordId).Order());

        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, restricted);
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, restrictedReport);

        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        var changed = await Assert.ThrowsAsync<DomainException>(() => Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version))));
        Assert.Equal(PublicOutputCodes.Changed, changed.Code);
        Assert.DoesNotContain("order", changed.Message, StringComparison.OrdinalIgnoreCase);
        ActAs(UserA, AgencyA);
        ActWith(null);
        var again = await PrepareBlotterAsync(await ApprovedDateAsync(incident));
        Assert.Equal(new[] { incident, other }.Order(), again.Rows.Select(r => r.RecordId).Order());
        Assert.Equal(0, again.LeftOut);
    }

    [Fact]
    public async Task An_arrest_of_a_dropped_or_left_out_incident_goes_the_same_way_as_a_restricted_arrest()
    {
        var sealedIncident = await IncidentAsync("26-310001", null, ("220", Plain()));
        await OpenAsync(sealedIncident);
        var internalIncident = await IncidentAsync("26-310002", null, ("220", Plain()));
        await OpenAsync(internalIncident);
        var juvenileIncident = await IncidentAsync("26-310003", null, ("220", Plain()));
        await OpenAsync(juvenileIncident);
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        async Task<Guid> Arrested(string number, Guid? incident) =>
            await ArrestAsync(await CreateNameAsync("ARRESTED", number, new DateTime(1980, 1, 1)), number, null, [theft], incident);
        var onSealed = await Arrested("AR-R1", sealedIncident);
        var onInternal = await Arrested("AR-R2", internalIncident);
        var onJuvenile = await Arrested("AR-R3", juvenileIncident);
        var sealedArrest = await Arrested("AR-R4", null);
        var sensitiveArrest = await Arrested("AR-R5", null);
        var plain = await Arrested("AR-R6", null);
        // Restricted once the arrests exist: linking an arrest restamps its incident's Juvenile flag from the people on it.
        await RestrictAsync(sealedIncident, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed);
        await RestrictAsync(internalIncident, RestrictableRecordTypes.Incident, RecordRestrictions.Internal);
        await RestrictAsync(juvenileIncident, RestrictableRecordTypes.Incident, RecordRestrictions.Juvenile);
        await RestrictAsync(sealedArrest, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed);
        await RestrictAsync(sensitiveArrest, RestrictableRecordTypes.Arrest, RecordRestrictions.Sensitive);

        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(sealedIncident));

        // Only the plain arrest is on it. The sealed and internal records, and the arrests of those incidents, are dropped
        // silently; the juvenile incident, the arrest of it and the sensitive arrest are left out and counted (D37, D39(a)).
        Assert.Equal([plain], blotter.Rows.Select(r => r.RecordId));
        Assert.Equal(3, blotter.LeftOut);
        foreach (var never in new[] { onSealed, onInternal, onJuvenile, sealedArrest, sensitiveArrest })
            Assert.DoesNotContain(blotter.Rows, r => r.RecordId == never);
    }

    [Fact]
    public async Task An_arrest_linked_to_a_crime_against_a_person_prints_no_place_and_an_unfounded_one_counts()
    {
        var maple = await LocationAsync("4521", "Maple", "78702");
        var main = await LocationAsync("1234", "Main", "78701");
        var assault = await IncidentAsync("26-320001", maple, ("13A", Plain(weapon: "20")));
        await OpenAsync(assault);
        // A burglary with an assault that was unfounded: still only its area (D38), as an unfounded sensitive offense still
        // reduces a row (D39(b)).
        var burglary = await IncidentAsync("26-320002", main, ("220", Plain()), ("13B", Plain(attempted: "U", weapon: "40")));
        await OpenAsync(burglary);
        var weapon = await ChargeAsync("52990001", "UNLAWFUL CARRYING WEAPON", "520", OffenseLevel.ClassAMisdemeanor);
        var arrest = await ArrestAsync(await CreateNameAsync("CARRIER", "WILL", new DateTime(1980, 1, 1)), "AR-P1", maple, [weapon], assault);

        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(assault));

        Assert.Equal("ZIP code 78702", Row(blotter, assault).Printed.Where);
        // The weapons charge is against society, but the assault's place is given by area only, so the arrest at it gives none.
        var arrestRow = Row(blotter, arrest);
        Assert.Equal(BlotterTreatment.Full, arrestRow.Treatment);
        Assert.Null(arrestRow.Printed.Where);
        Assert.Equal("26-320001", arrestRow.Printed.LinkedIncident);
        Assert.Equal("ZIP code 78701", Row(blotter, burglary).Printed.Where);
        Assert.DoesNotContain("block of Maple", PrintedText(blotter));
        Assert.DoesNotContain("block of Main", PrintedText(blotter));
    }

    [Fact]
    public async Task Sensitive_offenses_family_violence_bias_and_protected_people_reduce_the_whole_row()
    {
        var main = await LocationAsync("1234", "Main", "78701");
        var withRape = await IncidentAsync("26-400001", main, ("220", Plain()), ("11A", Plain(weapon: "40")));
        await OpenAsync(withRape);
        var unfoundedRape = await IncidentAsync("26-400002", main, ("220", Plain()), ("11A", Plain(attempted: "U", weapon: "40")));
        await OpenAsync(unfoundedRape);
        var hate = await IncidentAsync("26-400003", main, ("220", Plain(bias: "11")));
        await OpenAsync(hate);
        var childWitness = await IncidentAsync("26-400004", main, ("220", Plain()));
        await LinkAsync(childWitness, await CreateNameAsync("LITTLE", "LISA", DateTime.UtcNow.Date.AddYears(-10)), "Witness");
        await OpenAsync(childWitness);
        var family = await IncidentAsync("26-400005", main, ("13B", Plain(weapon: "40")));
        await Send(new SetTexasFamilyViolenceCommand(family, true));
        await OpenAsync(family);
        // Only the family violence section says so (post-MVP item 7): Yes, or Possible while nobody has settled it.
        var answered = await IncidentAsync("26-400007", main, ("13B", Plain(weapon: "40")));
        await Send(new SaveFamilyViolenceCommand(answered, null, new("Yes", Victims: [])));
        await OpenAsync(answered);
        var possible = await IncidentAsync("26-400008", main, ("13B", Plain(weapon: "40")));
        await Send(new SaveFamilyViolenceCommand(possible, null, new("Possible", Victims: [])));
        await OpenAsync(possible);
        var answeredNo = await IncidentAsync("26-400009", main, ("13B", Plain(weapon: "40")));
        await Send(new SaveFamilyViolenceCommand(answeredNo, null, new("No", Victims: [])));
        await OpenAsync(answeredNo);
        // An arrest for a sensitive charge whose incident is still a draft: reduced, by its own charge.
        var draft = await IncidentAsync("26-400006", main, ("220", Plain()));
        var sexualAssault = await ChargeAsync("11990001", "SEXUAL ASSAULT", "11A", OffenseLevel.SecondDegreeFelony);
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "ARRESTEE", new DateTime(1980, 2, 2)), "AR-S", main, [sexualAssault], draft);

        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(withRape));

        foreach (var id in new[] { withRape, unfoundedRape, hate, childWitness, family, answered, possible, arrest })
        {
            var row = Row(blotter, id);
            Assert.Equal(BlotterTreatment.Reduced, row.Treatment);
            Assert.Null(row.Printed.Number);
            Assert.Null(row.Printed.Where);
            Assert.Null(row.Printed.Status);
            Assert.Null(row.Printed.LinkedIncident);
            Assert.DoesNotContain("between", row.Printed.When);
            Assert.DoesNotContain("Rape", row.Printed.What);
            Assert.DoesNotContain("SEXUAL", row.Printed.What);
        }
        Assert.Equal("Crime against a person; Crime against property", Row(blotter, withRape).Printed.What);
        // An unfounded offense prints nowhere, but still reduces its incident's row (D39(b)).
        Assert.Equal("Crime against property", Row(blotter, unfoundedRape).Printed.What);
        Assert.Equal("Crime against a person", Row(blotter, arrest).Printed.What);
        Assert.Equal(BlotterTreatment.Full, Row(blotter, answeredNo).Treatment);
        // The draft itself is not on the blotter.
        Assert.DoesNotContain(blotter.Rows, r => r.RecordId == draft);
    }

    [Fact]
    public async Task What_the_nibrs_segments_say_protects_a_row_a_charge_on_several_codes_a_child_or_unknown_victim_or_a_juvenile_arrestee()
    {
        // A sexual assault of a child as the Texas table maps it, to three codes: the fact holds none, the charge is sensitive.
        var childAssault = await ChargeAsync("11990002", "SEXUAL ASSLT CHILD", ["11A", "11B", "11C"], OffenseLevel.SecondDegreeFelony);
        var bySeveral = await ArrestAsync(await CreateNameAsync("ADULT", "ONE", new DateTime(1980, 2, 2)), "AR-N1", null, [childAssault]);
        // A charge the agency maps itself, with the arrest's NIBRS offense (DE 45) a sexual assault.
        var unmapped = await ChargeAsync("11990099", "SEXUAL ASSAULT", [], OffenseLevel.SecondDegreeFelony);
        var byArrestOffense = await ArrestAsync(await CreateNameAsync("ADULT", "TWO", new DateTime(1980, 2, 2)), "AR-N2", null, [unmapped]);
        await Send(new AcquireArrestLockCommand(byArrestOffense));
        await Send(new UpdateArrestNibrsCommand(byArrestOffense, new NibrsArresteeDetails { ArrestOffenseCode = "11A" }));
        // A juvenile known only by the arrestee segment's age (DE 47): left out (D39(a)).
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        var youngBySegment = await ArrestAsync(await CreateNameAsync("NOBIRTH", "DATE", null), "AR-N3", null, [theft]);
        await Send(new AcquireArrestLockCommand(youngBySegment));
        await Send(new UpdateArrestNibrsCommand(youngBySegment, new NibrsArresteeDetails { Age = "15" }));
        // An incident whose only juvenile is that arrestee of a linked arrest, by DE 47 alone: left out, never held for its
        // preparer to confirm an age the record already gives.
        var main = await LocationAsync("1234", "Main", "78701");
        var burglary = await IncidentAsync("26-410003", main, ("220", Plain()));
        await OpenAsync(burglary);
        var youngOnIncident = await ArrestAsync(await CreateNameAsync("NOBIRTH", "EITHER", null), "AR-N4", main, [theft], burglary);
        await Send(new AcquireArrestLockCommand(youngOnIncident));
        await Send(new UpdateArrestNibrsCommand(youngOnIncident, new NibrsArresteeDetails { Age = "15" }));
        // Victims recorded only on the NIBRS victim segment, with no name: a child, and one of unknown age.
        var childVictim = await IncidentAsync("26-410001", null, ("13B", Plain(weapon: "40")));
        await Send(new SaveIncidentVictimCommand(childVictim, null, new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["13B"], Age = "09", Sex = "F", Race = "W" }));
        await OpenAsync(childVictim);
        var unknownVictim = await IncidentAsync("26-410002", null, ("13B", Plain(weapon: "40")));
        await Send(new SaveIncidentVictimCommand(unknownVictim, null, new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["13B"], Age = "00", Sex = "F", Race = "W" }));
        await OpenAsync(unknownVictim);

        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(childVictim));

        foreach (var id in new[] { bySeveral, byArrestOffense, childVictim, unknownVictim })
        {
            var row = Row(blotter, id);
            Assert.Equal(BlotterTreatment.Reduced, row.Treatment);
            Assert.Null(row.Printed.Number);
            Assert.Null(row.Printed.Where);
            Assert.DoesNotContain("between", row.Printed.When);
        }
        Assert.DoesNotContain("SEXUAL", PrintedText(blotter));
        foreach (var never in new[] { youngBySegment, burglary, youngOnIncident })
            Assert.DoesNotContain(blotter.Rows, r => r.RecordId == never);
        Assert.DoesNotContain("26-410003", PrintedText(blotter));
        Assert.Equal(3, blotter.LeftOut);

        // The arrest held for a court order (roadmap 1.20, D29) decides nothing about its incident, as if it were gone.
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, youngOnIncident);
        var without = await PrepareBlotterAsync(await ApprovedDateAsync(childVictim));
        Assert.Equal(BlotterTreatment.Full, Row(without, burglary).Treatment);
        Assert.DoesNotContain(without.Rows, r => r.RecordId == youngOnIncident);
        Assert.Equal(1, without.LeftOut);
    }

    [Fact]
    public async Task A_row_concerning_a_person_of_unknown_age_is_held_until_its_preparer_confirms_or_leaves_it_out()
    {
        var incident = await IncidentAsync("26-500001", null, ("220", Plain()));
        var unknown = await CreateNameAsync("NOAGE", "VICTIM");
        await LinkAsync(incident, unknown, "Victim");
        await OpenAsync(incident);
        var date = await ApprovedDateAsync(incident);

        var held = await PrepareBlotterAsync(date);
        var row = Row(held, incident);
        Assert.Equal(BlotterTreatment.Held, row.Treatment);
        Assert.Equal(1, held.Held);
        Assert.Equal(0, held.Entries);
        var person = Assert.Single(row.HeldPeople);
        Assert.False(person.Confirmed);
        Assert.DoesNotContain("NOAGE", person.Label);
        // Held rows are named for the preparer: the list's audit names every record on it, held ones included.
        Assert.Contains(held.GetAuditSubjects(), s => s.RecordId == incident);

        // A decision must name what the blotter holds.
        var refused = await Assert.ThrowsAsync<DomainException>(() => PrepareBlotterAsync(date, confirmed: ["name.0.child"]));
        Assert.Equal("public-output.decision", refused.Code);

        var confirmed = await PrepareBlotterAsync(date, confirmed: [person.Key]);
        Assert.Equal(BlotterTreatment.Full, Row(confirmed, incident).Treatment);
        Assert.Equal(1, confirmed.Entries);
        Assert.Equal(0, confirmed.Held);

        var leftOut = await PrepareBlotterAsync(date, leftOut: [row.Key]);
        Assert.Equal(BlotterTreatment.LeftOut, Row(leftOut, incident).Treatment);
        Assert.Equal(0, leftOut.Entries);

        // A held row cannot be issued.
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        var issue = await Assert.ThrowsAsync<DomainException>(() => Send(new IssuePublicOutputCommand(held.Id, Guid.Parse(held.Version))));
        Assert.Equal(PublicOutputCodes.HeldRows, issue.Code);
    }

    [Fact]
    public async Task An_incident_with_no_Group_A_offense_that_is_not_unfounded_is_not_on_the_blotter()
    {
        var plain = await IncidentAsync("26-600001", null, ("220", Plain()));
        await OpenAsync(plain);
        var unfounded = await IncidentAsync("26-600003", null, ("220", Plain(attempted: "U")));
        await OpenAsync(unfounded);
        var none = await IncidentAsync("26-600004", null);
        await OpenAsync(none);

        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(plain));

        Assert.Equal([plain], blotter.Rows.Select(r => r.RecordId));
        Assert.Equal(0, blotter.LeftOut);
    }

    [Fact]
    public async Task The_agencys_time_and_location_precision_apply()
    {
        var main = await LocationAsync("1234", "Main", "78701");
        var incident = await IncidentAsync("26-650001", main, ("220", Plain()));
        await OpenAsync(incident);
        await SetAsync(ConfigurationKeys.BlotterTimePrecision, ReportSettingValues.ToFourHours);
        await SetAsync(ConfigurationKeys.PublicLocationPrecision, ReportSettingValues.Area);

        var row = Row(await PrepareBlotterAsync(await ApprovedDateAsync(incident)), incident);

        Assert.Contains("between 20:00 and 00:00", row.Printed.When);
        Assert.Equal("ZIP code 78701", row.Printed.Where);
    }

    /// <summary>
    /// Roadmap 1.12, D24: a place's name or description can be a shelter's or a person's, so it never leaves, whatever the agency's
    /// precision; a place with no street prints its ZIP code, or nothing. An intersection prints its two streets.
    /// </summary>
    [Fact]
    public async Task A_place_prints_its_area_only_and_an_intersection_its_two_streets()
    {
        async Task<Guid> PlaceAsync(LocationContent content)
        {
            var location = new LocationFactory().Create(JurisdictionId, content);
            await using var db = CreateDb();
            db.Locations.Add(location);
            await db.SaveChangesAsync();
            return location.Id;
        }
        var shelter = await IncidentAsync("26-651001", await PlaceAsync(new LocationContent
        {
            Kind = LocationKinds.NamedPlace, PlaceNames = ["Marigold Shelter", "The Yellow House"], City = "Austin", Zip = "78701",
        }), ("220", Plain()));
        var camp = await IncidentAsync("26-651002", await PlaceAsync(new LocationContent
        {
            Kind = LocationKinds.DescribedPlace, PlaceDescription = "Tent behind the grain elevator", City = "Austin",
        }), ("220", Plain()));
        var point = await IncidentAsync("26-651003", await PlaceAsync(new LocationContent
        {
            Kind = LocationKinds.CoordinatesOnly, Latitude = 30.2672, Longitude = -97.7431,
        }), ("220", Plain()));
        var corner = await IncidentAsync("26-651004", await PlaceAsync(new LocationContent
        {
            Kind = LocationKinds.Intersection, StreetAddress = "1234 Lamar", CrossStreetName = "Fifth", City = "Austin", Zip = "78701",
            PlaceNames = ["Marigold Corner"], PlaceDescription = "By the Marigold sign",
        }), ("220", Plain()));
        var named = await IncidentAsync("26-651005", await PlaceAsync(new LocationContent
        {
            StreetNumber = "4521", StreetAddress = "Maple", AptSuite = "400", UnitType = "STE", City = "Austin", Zip = "78702", PlaceNames = ["Marigold Court"],
        }), ("220", Plain()));
        foreach (var incident in new[] { shelter, camp, point, corner, named })
            await OpenAsync(incident);

        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(shelter));

        Assert.Equal("ZIP code 78701", Row(blotter, shelter).Printed.Where);
        Assert.True(string.IsNullOrEmpty(Row(blotter, camp).Printed.Where));
        Assert.True(string.IsNullOrEmpty(Row(blotter, point).Printed.Where));
        Assert.Equal("Lamar & Fifth", Row(blotter, corner).Printed.Where);
        Assert.Equal("4500 block of Maple", Row(blotter, named).Printed.Where);
        var printed = System.Text.Json.JsonSerializer.Serialize(blotter);
        Assert.All(["Marigold", "Yellow House", "grain elevator", "30.2672", "1234", "STE"],
            secret => Assert.DoesNotContain(secret, printed, StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------------------------------------
    // Who may prepare, and when (D27, D34, D37, question 2)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Preparing_needs_the_restricted_permissions_each_read_and_one_of_the_agencys_preparer_roles()
    {
        var incident = await IncidentAsync("26-700001", null, ("220", Plain()));
        await OpenAsync(incident);
        var date = await ApprovedDateAsync(incident);
        await FactsReadyAsync();
        var command = RolePermissions.For(RoleNames.Command);

        foreach (var lacking in new[] { Permissions.RestrictedSensitive, Permissions.RestrictedJuvenile, Permissions.ArrestRead, Permissions.LocationRead })
        {
            ActInRole(RoleNames.Command, command.Where(p => p != lacking).ToHashSet(StringComparer.Ordinal));
            var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new PrepareMediaBlotterCommand(date)));
            Assert.Equal(lacking, refused.Permission);
        }

        // A read held narrower than agency (roadmap 1.3, PR 5) is refused as one not held: what leaves the agency covers all of it.
        ActInRole(RoleNames.Command, command);
        ActWith(command, new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Unit });
        var narrower = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new PrepareMediaBlotterCommand(date)));
        Assert.Equal(Permissions.IncidentRead, narrower.Permission);
        Assert.Contains("for the whole agency", narrower.Message);

        // Holding everything is not enough outside the agency's preparer roles (Command by default).
        ActInRole(RoleNames.Supervisor, command);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrepareMediaBlotterCommand(date)));

        // An agency may name another role, once that role holds what a preparer needs (the default Admin role does not).
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SetAsync(ConfigurationKeys.PublicOutputPreparerRoles, "Command,Admin"));
        await SetAsync(ConfigurationKeys.PublicOutputPreparerRoles, "None");
        ActInRole(RoleNames.Command, command);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrepareMediaBlotterCommand(date)));
        await SetAsync(ConfigurationKeys.PublicOutputPreparerRoles, "Command");
        ActInRole(RoleNames.Command, command);
        Assert.Equal([incident], (await Send(new PrepareMediaBlotterCommand(date))).Rows.Select(r => r.RecordId));
    }

    [Fact]
    public async Task A_public_output_is_neither_prepared_nor_issued_while_records_are_queued()
    {
        var incident = await IncidentAsync("26-750001", null, ("220", Plain()));
        await OpenAsync(incident);
        var date = await ApprovedDateAsync(incident);
        var prepared = await PrepareBlotterAsync(date);
        await using (var db = CreateDb())
        {
            db.ReportFactsQueue.Add(new ReportFactsQueueEntry(JurisdictionId, AgencyA, ReportFactRecordTypes.Incident, incident, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        ActInRole(RoleNames.Command);
        await Assert.ThrowsAsync<ReportFactsBuildingException>(() => Send(new PrepareMediaBlotterCommand(date)));
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        await Assert.ThrowsAsync<ReportFactsBuildingException>(() => Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version))));
    }

    // ---------------------------------------------------------------------------------------------
    // Issue (D40)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_second_person_issues_the_blotter_and_it_is_stored_as_it_left_with_its_records()
    {
        var main = await LocationAsync("1234", "Main", "78701");
        var burglary = await IncidentAsync("26-800001", main, ("220", Plain()));
        await LinkAsync(burglary, await CreateNameAsync("SMITHERS", "WAYLON", new DateTime(1980, 1, 1)), "Suspect");
        await OpenAsync(burglary);
        var rape = await IncidentAsync("26-800002", main, ("11A", Plain(weapon: "40")));
        await OpenAsync(rape);
        var date = await ApprovedDateAsync(burglary);
        var prepared = await PrepareBlotterAsync(date);

        // D40: whoever prepared it may not issue it under the default separation.
        ActInRole(RoleNames.Command);
        var separation = await Assert.ThrowsAsync<DomainException>(() => Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version))));
        Assert.Equal(PublicOutputCodes.Separation, separation.Code);

        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new IssuePublicOutputCommand(prepared.Id, Guid.NewGuid())));
        var issued = await Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version)));

        Assert.Equal(new[] { burglary, rape }.Order(), issued.Records.Select(r => r.RecordId!.Value).Order());
        await using (var db = CreateDb())
        {
            var output = await db.RecordOutputs.SingleAsync(o => o.Id == db.IssuedPublicOutputs.Where(i => i.Id == issued.Id).Select(i => i.OutputId).Single());
            Assert.Equal((RecordOutputs.Release, RecordOutputs.MediaBlotter), (output.Kind, output.OutputType));
            Assert.Null(output.SubjectId);
            Assert.Equal(2, output.RowCount);
            Assert.Equal($"Media blotter for {date:MM/dd/yyyy}", output.FilterDescription);
            var stored = await db.IssuedPublicOutputs.SingleAsync(i => i.Id == issued.Id);
            Assert.Equal((UserA, UserB), (stored.PreparedByUserId, stored.IssuedByUserId));
            Assert.Equal(2, stored.Records.Count);
            Assert.True((await db.PreparedPublicOutputs.SingleAsync(p => p.Id == prepared.Id)).IsIssued);
        }

        // The stored file is what left: the public marking, the full row, the reduced row with no number, and no name.
        var file = await Send(new GetIssuedPublicOutputFileQuery(issued.Id));
        var text = Encoding.UTF8.GetString(file.Content);
        Assert.Contains("Issued for the public.", text);
        Assert.Contains("26-800001", text);
        Assert.Contains("1200 block of Main", text);
        Assert.DoesNotContain("26-800002", text);
        Assert.DoesNotContain("SMITHERS", text);
        Assert.DoesNotContain("Rape", text);
        Assert.Equal(issued.Sha256, IssuedPublicOutputFile.HashOf(file.Content));
        Assert.Equal(issued.Records.OrderBy(r => r.RecordType).ThenBy(r => r.RecordId), file.Records.OrderBy(r => r.RecordType).ThenBy(r => r.RecordId));

        // Handed out only to a reader of what it holds, as a 1.19 copy: each read it needs, but not the restricted ones (it
        // holds no juvenile or sensitive record).
        var command = RolePermissions.For(RoleNames.Command);
        foreach (var lacking in new[] { Permissions.IncidentRead, Permissions.ArrestRead, Permissions.LocationRead })
        {
            ActInRole(RoleNames.Command, command.Where(p => p != lacking).ToHashSet(StringComparer.Ordinal));
            Assert.Equal(lacking, (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetIssuedPublicOutputFileQuery(issued.Id)))).Permission);
        }
        // Each refusal's audit row is Denied and names the output asked for (the download above is the one that succeeded).
        await using (var db = CreateDb())
        {
            var refusals = await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.RequestName == nameof(GetIssuedPublicOutputFileQuery)
                    && a.Outcome != Modules.Records.Application.Abstractions.Audit.AuditOutcomes.Succeeded)
                .ToListAsync();
            Assert.Equal(3, refusals.Count);
            Assert.All(refusals, r => Assert.Equal((Modules.Records.Application.Abstractions.Audit.AuditOutcomes.Denied, "PublicOutput", issued.Id),
                (r.Outcome, r.RecordType, r.AggregateId)));
        }
        // Nor to one who reads narrower than agency (roadmap 1.3, PR 5).
        ActInRole(RoleNames.Command, command);
        ActWith(command, new Dictionary<string, PermissionScope> { [Permissions.ArrestRead] = PermissionScope.Own });
        Assert.Equal(Permissions.ArrestRead,
            (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetIssuedPublicOutputFileQuery(issued.Id)))).Permission);
        ActInRole(RoleNames.Command, command.Where(p => p is not (Permissions.RestrictedJuvenile or Permissions.RestrictedSensitive)).ToHashSet(StringComparer.Ordinal));
        Assert.Equal(file.Content, (await Send(new GetIssuedPublicOutputFileQuery(issued.Id))).Content);
        ActInRole(RoleNames.Command);

        // Another agency's output is not found, as one that does not exist (thrown, so the audit row says NotFound and names it,
        // PublicOutputApiTests): never an answer of nothing.
        ActAs(UserB, AgencyB);
        Assert.Equal("Issued output not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetIssuedPublicOutputFileQuery(issued.Id)))).Message);
        Assert.Equal("Issued output not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetIssuedPublicOutputFileQuery(Guid.NewGuid())))).Message);
        ActAs(UserB, AgencyA);

        // Issued once: a correction is a new prepare and issue, which replaces it and says so.
        Assert.Equal("public-output.issued",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version))))).Code);
        Guid current;
        await using (var db = CreateDb())
            current = await db.PreparedPublicOutputs.Where(p => p.Id == prepared.Id).Select(p => p.ContentVersion).SingleAsync();
        Assert.Equal("public-output.issued", (await Assert.ThrowsAsync<DomainException>(() => Send(new IssuePublicOutputCommand(prepared.Id, current)))).Code);
        ActAs(UserA, AgencyA);
        var again = await PrepareBlotterAsync(date);
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        var correction = await Send(new IssuePublicOutputCommand(again.Id, Guid.Parse(again.Version)));
        Assert.Equal(issued.Id, correction.ReplacesId);
        Assert.Contains($"Replaces output {issued.OutputNumber}", Encoding.UTF8.GetString((await Send(new GetIssuedPublicOutputFileQuery(correction.Id))).Content));
        // The first file never changes.
        Assert.Equal(file.Content, (await Send(new GetIssuedPublicOutputFileQuery(issued.Id))).Content);
        Assert.Equal(2, (await Send(new GetIssuedPublicOutputsQuery())).Count);
    }

    /// <summary>
    /// Roadmap 1.20 (3.3 D25): a blotter issued with a record on it that was sealed since is kept as it left, and is the custodian of records' alone: to
    /// anybody else it is one that does not exist, in the list, behind a correction and by its address. A blotter with none on it stays everybody's.
    /// </summary>
    [Fact]
    public async Task A_blotter_issued_before_a_record_on_it_was_sealed_is_the_custodians_alone()
    {
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        var incident = await IncidentAsync("26-805001", null, ("220", Plain()));
        await OpenAsync(incident);
        var arrest = await ArrestAsync(await CreateNameAsync("ARRESTED", "LEE", new DateTime(1980, 1, 1)), "AR-SB1", null, [theft], incident);
        var date = await ApprovedDateAsync(incident);

        async Task<IssuedPublicOutputDto> IssuedAsync()
        {
            var prepared = await PrepareBlotterAsync(date);
            AsIssuer(custodian: false);
            return await Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version)));
        }
        var first = await IssuedAsync();
        Assert.Contains(first.Records, r => r.RecordId == arrest);
        var content = (await Send(new GetIssuedPublicOutputFileQuery(first.Id))).Content;

        await RestrictAsync(arrest, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed);
        var correction = await IssuedAsync();
        Assert.Equal([incident], correction.Records.Select(r => r.RecordId!.Value));
        // Neither the answer nor the page that leaves says that there was another; the register keeps it.
        Assert.Null(correction.ReplacesId);
        Assert.DoesNotContain("Replaces output", Encoding.UTF8.GetString((await Send(new GetIssuedPublicOutputFileQuery(correction.Id))).Content));
        Guid preparedFirst;
        await using (var db = CreateDb())
            preparedFirst = await db.IssuedPublicOutputs.Where(o => o.Id == first.Id).Select(o => o.PreparedOutputId).SingleAsync();
        Assert.Null(await Send(new GetPreparedPublicOutputQuery(preparedFirst)));
        Assert.Equal("Prepared output not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new IssuePublicOutputCommand(preparedFirst, Guid.NewGuid())))).Message);
        var listed = Assert.Single(await Send(new GetIssuedPublicOutputsQuery()));
        Assert.Equal((correction.Id, (Guid?)null), (listed.Id, listed.ReplacesId));
        Assert.Equal("Issued output not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetIssuedPublicOutputFileQuery(first.Id)))).Message);
        Assert.NotEmpty((await Send(new GetIssuedPublicOutputFileQuery(correction.Id))).Content);

        AsIssuer(custodian: true);
        Assert.Equal([(correction.Id, first.Id), (first.Id, (Guid?)null)], (await Send(new GetIssuedPublicOutputsQuery())).Select(o => (o.Id, o.ReplacesId)));
        Assert.Equal(content, (await Send(new GetIssuedPublicOutputFileQuery(first.Id))).Content);
        Assert.NotNull(await Send(new GetPreparedPublicOutputQuery(preparedFirst)));
    }

    /// <summary>
    /// The same of a blotter that was prepared and not issued: the sealed record's row, its number on the arrest's row, and both in the counts are left out,
    /// so the reader sees nothing of it. One held row less, and it can be issued.
    /// </summary>
    [Fact]
    public async Task A_prepared_blotter_shows_no_row_of_a_record_sealed_since()
    {
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        var printed = await IncidentAsync("26-806001", null, ("220", Plain()));
        await OpenAsync(printed);
        var arrest = await ArrestAsync(await CreateNameAsync("ARRESTED", "LEE", new DateTime(1980, 1, 1)), "AR-SB2", null, [theft], printed);
        var other = await IncidentAsync("26-806002", null, ("220", Plain()));
        await OpenAsync(other);
        var held = await IncidentAsync("26-806003", null, ("220", Plain()));
        await LinkAsync(held, await CreateNameAsync("NOAGE", "VICTIM"), "Victim");
        await OpenAsync(held);
        var prepared = await PrepareBlotterAsync(await ApprovedDateAsync(printed));
        Assert.Equal((3, 1, "26-806001"), (prepared.Entries, prepared.Held, Row(prepared, arrest).Printed.LinkedIncident));

        async Task<PreparedBlotterDto> ReadAsync()
        {
            var blotter = (await Send(new GetPreparedPublicOutputQuery(prepared.Id)))!.Blotter!;
            var listed = Assert.Single(await Send(new GetPreparedPublicOutputsQuery()));
            Assert.Equal((blotter.Entries, blotter.Held, blotter.MayIssue), (listed.Entries, listed.Held, listed.MayIssue));
            return blotter;
        }
        await RestrictAsync(held, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed);
        AsIssuer(custodian: false);
        var shown = await ReadAsync();
        Assert.Equal(new[] { printed, arrest, other }.Order(), shown.Rows.Select(r => r.RecordId).Order());
        Assert.Equal((3, 0, true), (shown.Entries, shown.Held, shown.MayIssue));

        await RestrictAsync(printed, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed);
        shown = await ReadAsync();
        Assert.Equal(new[] { arrest, other }.Order(), shown.Rows.Select(r => r.RecordId).Order());
        Assert.Equal((2, 0, (string?)null), (shown.Entries, shown.Held, Row(shown, arrest).Printed.LinkedIncident));
        Assert.DoesNotContain(shown.GetAuditSubjects(), s => s.RecordId == printed || s.RecordId == held);
        Assert.Equal(PublicOutputCodes.Changed,
            (await Assert.ThrowsAsync<DomainException>(() => Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version))))).Code);

        AsIssuer(custodian: true);
        Assert.Equal((3, 1, 4), ((await ReadAsync()).Entries, (await ReadAsync()).Held, (await ReadAsync()).Rows.Count));
    }

    /// <summary>
    /// An incident's row waits for the age of somebody arrested on it. Once that arrest is sealed the question names nobody and no arrest, on a
    /// blotter prepared before and on a new one: the row is one that could not be read, and is left out or waits for the custodian of records.
    /// </summary>
    [Fact]
    public async Task A_blotter_asks_no_age_of_a_person_on_a_sealed_arrest()
    {
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        var incident = await IncidentAsync("26-807001", null, ("220", Plain()));
        await OpenAsync(incident);
        var arrest = await ArrestAsync(await CreateNameAsync("NOAGE", "ARRESTED"), "AR-SB3", null, [theft], incident);
        var date = await ApprovedDateAsync(incident);
        var before = await PrepareBlotterAsync(date);
        var question = Assert.Single(Row(before, incident).HeldPeople);
        Assert.Contains(arrest.ToString(), question.Key);
        var confirmed = await PrepareBlotterAsync(date, confirmed: [question.Key]);
        Assert.Equal((2, 0), (confirmed.Entries, confirmed.Held));

        await RestrictAsync(arrest, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed);
        void AssertNobodyAsked(PreparedBlotterDto blotter)
        {
            var row = Assert.Single(blotter.Rows);
            Assert.Equal((incident, BlotterTreatment.Held, true, 0), (row.RecordId, row.Treatment, row.Unreadable, row.HeldPeople.Count));
            Assert.Equal((0, 1, false), (blotter.Entries, blotter.Held, blotter.MayIssue));
        }
        AsIssuer(custodian: false);
        foreach (var prepared in new[] { before, confirmed })
            AssertNobodyAsked((await Send(new GetPreparedPublicOutputQuery(prepared.Id)))!.Blotter!);
        AssertNobodyAsked(await PrepareBlotterAsync(date));
        Assert.Equal(BlotterTreatment.LeftOut, Row(await PrepareBlotterAsync(date, leftOut: [$"incident.{incident}"]), incident).Treatment);

        AsIssuer(custodian: true);
        Assert.Equal(2, (await Send(new GetPreparedPublicOutputQuery(before.Id)))!.Blotter!.Rows.Count);
    }

    /// <summary>
    /// A blotter that was issued stays as it went out where the sealed record is not on it itself: the report's row printed once somebody confirmed the
    /// age of the person arrested on another day, and does so still. The question, which names the arrest, is not shown.
    /// </summary>
    [Fact]
    public async Task An_issued_blotter_keeps_the_row_that_asked_the_age_of_a_person_on_an_arrest_sealed_since()
    {
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        var incident = await IncidentAsync("26-809001", null, ("220", Plain()));
        await OpenAsync(incident);
        var arrest = await ArrestAsync(await CreateNameAsync("NOAGE", "ARRESTED"), "AR-SB5", null, [theft], incident, arrestedAt: DateTime.UtcNow.Date.AddDays(-9).AddHours(10));
        var date = await ApprovedDateAsync(incident);
        var question = Assert.Single(Row(await PrepareBlotterAsync(date), incident).HeldPeople);
        var prepared = await PrepareBlotterAsync(date, confirmed: [question.Key]);
        AsIssuer(custodian: false);
        var issued = await Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version)));
        Assert.Equal([incident], issued.Records.Select(r => r.RecordId!.Value));

        async Task AssertShownAsync(params string[] questions)
        {
            var blotter = (await Send(new GetPreparedPublicOutputQuery(prepared.Id)))!.Blotter!;
            var row = Assert.Single(blotter.Rows);
            Assert.Equal((incident, Row(prepared, incident).Treatment, false), (row.RecordId, row.Treatment, row.Unreadable));
            Assert.Equal(questions, row.HeldPeople.Select(p => p.Key));
            Assert.Equal((issued.Entries, 0), (blotter.Entries, blotter.Held));
        }
        await AssertShownAsync(question.Key);
        await RestrictAsync(arrest, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed);
        await AssertShownAsync();
        AsIssuer(custodian: true);
        await AssertShownAsync(question.Key);
    }

    /// <summary>
    /// The same of somebody who is not an offender, a witness on the arrest alone: their age is asked of the custodian of records, and of nobody else
    /// once the arrest is sealed. One who is on the report too is asked about as before.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_blotter_asks_no_age_of_a_witness_who_is_on_a_sealed_arrest_alone(bool onTheReportToo)
    {
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        var incident = await IncidentAsync("26-808001", null, ("220", Plain()));
        var witness = await CreateNameAsync("NOAGE", "WITNESS");
        if (onTheReportToo)
            await LinkAsync(incident, witness, "Witness");
        await OpenAsync(incident);
        var arrest = await ArrestAsync(await CreateNameAsync("ARRESTED", "LEE", new DateTime(1980, 1, 1)), "AR-SB4", null, [theft], incident);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, arrest, witness, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        var date = await ApprovedDateAsync(incident);
        var question = Assert.Single(Row(await PrepareBlotterAsync(date), incident).HeldPeople);
        Assert.Contains(witness.ToString("N"), question.Key);

        await RestrictAsync(arrest, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed);
        var row = Row(await PrepareBlotterAsync(date), incident);
        Assert.Equal((BlotterTreatment.Held, !onTheReportToo), (row.Treatment, row.Unreadable));
        Assert.Equal(onTheReportToo ? [question.Key] : [], row.HeldPeople.Select(p => p.Key));

        row = Row(await PrepareBlotterAsync(date, permissions: RolePermissions.For(RoleNames.Command).Append(Permissions.RestrictedSealed).ToHashSet()), incident);
        Assert.Equal((BlotterTreatment.Held, false), (row.Treatment, row.Unreadable));
        Assert.Equal([question.Key], row.HeldPeople.Select(p => p.Key));
    }

    /// <summary>A second person who may issue, and with it the custodian of records' own permission or not.</summary>
    private void AsIssuer(bool custodian)
    {
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command, custodian ? RolePermissions.For(RoleNames.Command).Append(Permissions.RestrictedSealed).ToHashSet() : null);
    }

    [Fact]
    public async Task An_issue_whose_audit_row_was_not_written_is_confirmed_only_by_an_issuer_who_holds_what_issuing_needs()
    {
        var incident = await IncidentAsync("26-810001", null, ("220", Plain()));
        await OpenAsync(incident);
        var date = await ApprovedDateAsync(incident);
        var prepared = await PrepareBlotterAsync(date);
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        var issued = await Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version)));

        // As if the request's access row had failed after the save: the output was never confirmed (#330), so it is not handed out.
        Guid version;
        await using (var db = CreateDb())
        {
            var output = await db.RecordOutputs.SingleAsync(o => o.Id == db.IssuedPublicOutputs.Where(i => i.Id == issued.Id).Select(i => i.OutputId).Single());
            db.Entry(output).Property(nameof(RecordOutput.Outcome)).CurrentValue = RecordOutputs.Prepared;
            await db.SaveChangesAsync();
            version = await db.PreparedPublicOutputs.Where(p => p.Id == prepared.Id).Select(p => p.ContentVersion).SingleAsync();
        }
        Assert.Equal("public-output.unconfirmed", (await Assert.ThrowsAsync<DomainException>(() => Send(new GetIssuedPublicOutputFileQuery(issued.Id)))).Code);
        // The refused download's audit row names the output asked for.
        await using (var db = CreateDb())
        {
            var refusal = await db.AuditLogReadModels.IgnoreQueryFilters()
                .SingleAsync(a => a.RequestName == nameof(GetIssuedPublicOutputFileQuery));
            Assert.Equal((Modules.Records.Application.Abstractions.Audit.AuditOutcomes.Rejected, "PublicOutput", issued.Id),
                (refusal.Outcome, refusal.RecordType, refusal.AggregateId));
        }

        // Confirming it hands it over, so it takes what issuing takes: someone without the restricted permissions is refused.
        var command = RolePermissions.For(RoleNames.Command);
        ActInRole(RoleNames.Command, command.Where(p => p != Permissions.RestrictedJuvenile).ToHashSet(StringComparer.Ordinal));
        Assert.Equal(Permissions.RestrictedJuvenile,
            (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new IssuePublicOutputCommand(prepared.Id, version)))).Permission);
        await using (var db = CreateDb())
            Assert.Equal(RecordOutputs.Prepared, (await db.RecordOutputs.SingleAsync(o => o.Kind == RecordOutputs.Release)).Outcome);

        // Found from the issued list, and confirmed with the version its issuer read before the issue changed it.
        ActInRole(RoleNames.Command);
        Assert.Equal(prepared.Id, Assert.Single(await Send(new GetIssuedPublicOutputsQuery())).PreparedId);
        var again = await Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version)));
        Assert.Equal((issued.Id, issued.OutputNumber, issued.Sha256), (again.Id, again.OutputNumber, again.Sha256));
        await using (var db = CreateDb())
        {
            Assert.Equal(RecordOutputs.Completed, (await db.RecordOutputs.SingleAsync(o => o.Kind == RecordOutputs.Release)).Outcome);
            Assert.Equal(1, await db.IssuedPublicOutputFiles.CountAsync());
        }
        Assert.Equal(issued.Sha256, IssuedPublicOutputFile.HashOf((await Send(new GetIssuedPublicOutputFileQuery(issued.Id))).Content));

        // A stored file that is gone is never handed out as anything else: the output is not found, as a 1.19 copy's is.
        await using (var db = CreateDb())
            await db.IssuedPublicOutputFiles.IgnoreQueryFilters().Where(f => f.IssuedOutputId == issued.Id).ExecuteDeleteAsync();
        Assert.Equal("Issued output not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetIssuedPublicOutputFileQuery(issued.Id)))).Message);
    }

    [Fact]
    public async Task Only_a_reader_who_holds_what_issuing_needs_is_offered_the_issue()
    {
        var incident = await IncidentAsync("26-820001", null, ("220", Plain()));
        await OpenAsync(incident);
        var prepared = await PrepareBlotterAsync(await ApprovedDateAsync(incident));
        var command = RolePermissions.For(RoleNames.Command);

        ActAs(UserB, AgencyA);
        foreach (var lacking in new[] { Permissions.RestrictedSensitive, Permissions.RestrictedJuvenile, Permissions.ArrestRead })
        {
            ActInRole(RoleNames.Command, command.Where(p => p != lacking).ToHashSet(StringComparer.Ordinal));
            Assert.False(Assert.Single(await Send(new GetPreparedPublicOutputsQuery()), p => p.Id == prepared.Id).MayIssue);
        }
        ActInRole(RoleNames.Command);
        Assert.True(Assert.Single(await Send(new GetPreparedPublicOutputsQuery()), p => p.Id == prepared.Id).MayIssue);
    }

    [Fact]
    public async Task An_output_that_changed_since_it_was_prepared_is_not_issued_and_the_agency_may_let_a_preparer_issue()
    {
        var main = await LocationAsync("1234", "Main", "78701");
        var incident = await IncidentAsync("26-850001", main, ("220", Plain()));
        await OpenAsync(incident);
        var prepared = await PrepareBlotterAsync(await ApprovedDateAsync(incident));

        // The location is corrected after the blotter was prepared: what would print has changed.
        await using (var db = CreateDb())
        {
            var location = await db.Locations.SingleAsync(l => l.Id == main);
            db.Entry(location).Property(l => l.StreetNumber).CurrentValue = "4321";
            await db.SaveChangesAsync();
        }
        await RunFactsWorkerAsync();
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        var changed = await Assert.ThrowsAsync<DomainException>(() => Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version))));
        Assert.Equal(PublicOutputCodes.Changed, changed.Code);

        // A one-person unit lets the preparer issue (changed by someone who holds admin.config and reports.public).
        ActAs(UserA, AgencyA);
        await SetAsync(ConfigurationKeys.PublicOutputIssueSeparation, ReportSettingValues.PreparerMayIssue);
        var again = await PrepareBlotterAsync(await ApprovedDateAsync(incident));
        Assert.True(again.MayIssue);
        ActInRole(RoleNames.Command);
        var issued = await Send(new IssuePublicOutputCommand(again.Id, Guid.Parse(again.Version)));
        Assert.Equal("4300 block of Main", Row(again, incident).Printed.Where);
        Assert.Equal([incident], issued.Records.Select(r => r.RecordId!.Value));
    }

    // ---------------------------------------------------------------------------------------------
    // Public statistics (D37, D41, D43)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Public_statistics_count_what_the_nibrs_submission_counts_sealed_records_included_unless_the_agency_leaves_them_out()
    {
        var (start, occurred) = LastMonth();
        var plain = await IncidentAsync("26-900001", null, occurred, ("220", Plain()));
        await OpenAsync(plain);
        var sealedOne = await IncidentAsync("26-900002", null, occurred, ("120", Plain(weapon: "12")));
        await OpenAsync(sealedOne);
        await RestrictAsync(sealedOne, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed);
        var juvenile = await IncidentAsync("26-900003", null, occurred, ("13B", Plain(weapon: "40")));
        await LinkAsync(juvenile, await CreateNameAsync("YOUNG", "SAM", DateTime.UtcNow.Date.AddYears(-14)), "Suspect");
        await OpenAsync(juvenile);

        var counted = await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start);
        Assert.Equal([1, 1, 1], counted.Table.Rows.Select(r => r.Cells.Single().Value));
        Assert.Equal(3, counted.Table.Total!.Cells.Single().Value);
        Assert.Contains(counted.Table.Notes, n => n.Contains("agree with the agency's NIBRS submission", StringComparison.Ordinal));
        Assert.Equal(3, counted.GetAuditReportSummary().RecordsCounted);

        await SetAsync(ConfigurationKeys.PublicStatisticsRestrictedRecords, ReportSettingValues.LeaveRestrictedOut);
        var leftOut = await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start);
        Assert.Equal([0, 1, 1], leftOut.Table.Rows.Select(r => r.Cells.Single().Value));
        Assert.Contains(leftOut.Table.Notes, n => n.Contains("differ from the agency's NIBRS submission", StringComparison.Ordinal));
    }

    /// <summary>
    /// 3.3 D25: the report's row waits for the age of a person on an arrest the preparer may not know of. It is one whose protections
    /// they cannot read: held, until it is left out or somebody who may see the arrest answers.
    /// </summary>
    [Fact]
    public async Task A_row_that_waits_for_an_age_on_an_arrest_the_preparer_may_not_see_does_not_tell_of_it()
    {
        await SetAsync(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly);
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        var incident = await IncidentAsync("26-330001", null, ("220", Plain()));
        await OpenAsync(incident);
        var arrest = await ArrestAsync(await CreateNameAsync("ARRESTED", "AR-N4", null), "AR-N4", null, [theft], incident);
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, arrest);
        var date = await ApprovedDateAsync(incident);
        var prepared = Row(await PrepareBlotterAsync(date, permissions: new HashSet<string>(Permissions.Agency)), incident);
        Assert.False(prepared.Unreadable);
        var asked = Assert.Single(prepared.HeldPeople).Key;
        Assert.Contains(arrest.ToString(), asked);

        // Command prepares it, and does not hold the permission unless the agency gives it to them.
        var row = Row(await PrepareBlotterAsync(date), incident);

        Assert.Equal((BlotterTreatment.Held, true), (row.Treatment, row.Unreadable));
        Assert.Empty(row.HeldPeople);
        Assert.Equal("public-output.decision", (await Assert.ThrowsAsync<DomainException>(() => PrepareBlotterAsync(date, confirmed: [asked]))).Code);
    }

    /// <summary>
    /// 3.3 D24: an order of nondisclosure changes nothing that is reported to the state, so the public count agrees with it, whoever
    /// inside the agency may open the report; the agency's setting leaves it out as it does every restricted record.
    /// </summary>
    [Theory]
    [InlineData(NondisclosureAccesses.AllReaders)]
    [InlineData(NondisclosureAccesses.PermissionOnly)]
    public async Task Public_statistics_count_a_record_under_an_order_of_nondisclosure_unless_the_agency_leaves_them_out(string access)
    {
        await SetAsync(ConfigurationKeys.NondisclosureAccess, access);
        var (start, occurred) = LastMonth();
        await OpenAsync(await IncidentAsync("26-910001", null, occurred, ("220", Plain())));
        var restricted = await IncidentAsync("26-910002", null, occurred, ("220", Plain()));
        await OpenAsync(restricted);
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, restricted);

        var counted = await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start);
        Assert.Equal(2, counted.Table.Total!.Cells.Single().Value);

        await SetAsync(ConfigurationKeys.PublicStatisticsRestrictedRecords, ReportSettingValues.LeaveRestrictedOut);
        var leftOut = await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start);
        Assert.Equal(1, leftOut.Table.Total!.Cells.Single().Value);
    }

    [Fact]
    public async Task The_area_table_leaves_agency_only_offenses_out_of_every_area_and_says_so()
    {
        var (start, occurred) = LastMonth();
        var main = await LocationAsync("1234", "Main", "78701");
        var maple = await LocationAsync("4521", "Maple", "78702");
        var plain = await IncidentAsync("26-910001", main, occurred, ("220", Plain()));
        await OpenAsync(plain);
        var sexual = await IncidentAsync("26-910002", main, occurred, ("11A", Plain(weapon: "40")), ("220", Plain()));
        await OpenAsync(sexual);
        var hate = await IncidentAsync("26-910003", maple, occurred, ("220", Plain(bias: "11")));
        await OpenAsync(hate);
        var child = await IncidentAsync("26-910004", maple, occurred, ("13B", Plain(weapon: "40")));
        await Send(new SaveIncidentVictimCommand(child, null, new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["13B"], Age = "09", Sex = "F", Race = "W" }));
        await OpenAsync(child);
        // A victim aged "16 to 20" may be a child: judged by the youngest age of the range, not its middle (18).
        var mayBeChild = await IncidentAsync("26-910005", maple, occurred, ("13B", Plain(weapon: "40")));
        await Send(new SaveIncidentVictimCommand(mayBeChild, null, new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["13B"], Age = "1620", Sex = "F", Race = "W" }));
        await OpenAsync(mayBeChild);
        // A child known by the date of birth on her name, in the Victim role, with no victim segment at all.
        var childByBirth = await IncidentAsync("26-910006", maple, occurred, ("13B", Plain(weapon: "40")));
        await LinkAsync(childByBirth, await CreateNameAsync("SMALL", "SUE", occurred.Date.AddYears(-9)), "Victim");
        await OpenAsync(childByBirth);

        var table = (await PrepareStatisticsAsync(PublicTables.OffensesByArea, PublicOutputs.Month, start)).Table;

        // 78702 holds only a hate crime and three assaults whose victims are, or may be, children: it gets no column, since
        // one of zeros would say that agency-only offenses sit there.
        Assert.Equal(["78701", "none", "total"], table.Columns.Select(c => c.Key));
        var property = table.Rows.Single(r => r.Key == NibrsOffenseGroups.Property);
        // The plain burglary only. Never the hate crime's, and since the owner's ruling of 6 December not the burglary beside
        // the rape either: the rape reduces that incident's blotter row, so the blotter does not place it.
        Assert.Equal([1, 0, 1], property.Cells.Select(c => c.Value));
        Assert.All(table.Rows.Select(r => r.Cells.Single(c => c.Column == "total").Value), v => Assert.True(v <= 1));
        Assert.Equal(0, table.Rows.Single(r => r.Key == NibrsOffenseGroups.Violent).Cells.Single(c => c.Column == "total").Value);
        Assert.Equal(0, table.Rows.Single(r => r.Key == NibrsOffenseGroups.Other).Cells.Single(c => c.Column == "total").Value);
        Assert.All(table.Rows, r => Assert.Contains("excluding sexual, family violence, hate crime and child-victim offenses", r.Label));
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 1): the area table leaves out every incident the media blotter would not
    /// place, counts incidents (once each, in each category of its offenses), and says so.
    /// </summary>
    [Fact]
    public async Task The_area_table_counts_only_the_incidents_the_blotter_places_each_once()
    {
        var (start, occurred) = LastMonth();
        var main = await LocationAsync("1234", "Main", "78701");
        var maple = await LocationAsync("4521", "Maple", "78702");
        var noZip = await LocationAsync("300", "Oak", "");
        // Placed: a burglary with a theft (one incident, counted once), an aggravated assault (by its area only), and a
        // burglary at a street with no ZIP code (by its hundred block).
        var placed = await IncidentAsync("26-915001", main, occurred, ("220", Plain()), ("23H", Plain()));
        await OpenAsync(placed);
        var assault = await IncidentAsync("26-915002", maple, occurred, ("13A", Plain(weapon: "20")));
        await OpenAsync(assault);
        var unzipped = await IncidentAsync("26-915003", noZip, occurred, ("220", Plain()));
        await OpenAsync(unzipped);
        // Not placed: a juvenile suspect's (left out), a sealed one (dropped, though public statistics count it), one with a
        // witness whose age is unknown (held), an assault with no ZIP code (no place), and a burglary with no location.
        var juvenile = await IncidentAsync("26-915004", main, occurred, ("220", Plain()));
        await LinkAsync(juvenile, await CreateNameAsync("YOUNG", "SAM", occurred.Date.AddYears(-14)), "Suspect");
        await OpenAsync(juvenile);
        var sealedOne = await IncidentAsync("26-915005", main, occurred, ("220", Plain()));
        await OpenAsync(sealedOne);
        await RestrictAsync(sealedOne, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed);
        var held = await IncidentAsync("26-915006", main, occurred, ("220", Plain()));
        await LinkAsync(held, await CreateNameAsync("NOBIRTH", "WITNESS", null), "Witness");
        await OpenAsync(held);
        var placeless = await IncidentAsync("26-915007", noZip, occurred, ("13A", Plain(weapon: "20")));
        await OpenAsync(placeless);
        var nowhere = await IncidentAsync("26-915008", null, occurred, ("220", Plain()));
        await OpenAsync(nowhere);
        // Reduced: pornography, sensitive by default (ruling 2), and a hate crime.
        var obscene = await IncidentAsync("26-915009", main, occurred, ("370", Plain()));
        await OpenAsync(obscene);
        var hate = await IncidentAsync("26-915010", main, occurred, ("220", Plain(bias: "11")));
        await OpenAsync(hate);

        var table = (await PrepareStatisticsAsync(PublicTables.OffensesByArea, PublicOutputs.Month, start)).Table;

        Assert.StartsWith("Incidents shown by place", table.Title, StringComparison.Ordinal);
        Assert.Equal("Incidents", table.Unit);
        Assert.Contains("the media blotter shows in full with a place", table.Counting, StringComparison.Ordinal);
        Assert.Contains(table.Notes, n => n.Contains("only the reports the media blotter shows with a place", StringComparison.Ordinal));
        Assert.Equal(["78701", "78702", "none", "total"], table.Columns.Select(c => c.Key));
        int[] Figures(string row) => [.. (row == "total" ? table.Total! : table.Rows.Single(r => r.Key == row)).Cells.Select(c => c.Value!.Value)];
        Assert.Equal([1, 0, 1, 2], Figures(NibrsOffenseGroups.Property));
        Assert.Equal([0, 1, 0, 1], Figures(NibrsOffenseGroups.Violent));
        Assert.Equal([1, 1, 1, 3], Figures("total"));

        // Exactly the incidents the blotter of their day prints in full with a place.
        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(placed));
        Assert.Equal(new[] { placed, assault, unzipped }.Order(),
            blotter.Rows.Where(r => r.RecordType == AuditSubjects.Incident && r.Treatment == BlotterTreatment.Full && r.Printed.Where is not null)
                .Select(r => r.RecordId).Order());
        Assert.Equal(BlotterTreatment.Reduced, Row(blotter, obscene).Treatment);
        Assert.Equal(BlotterTreatment.Held, Row(blotter, held).Treatment);

        // The offenses table still counts every offense, as the NIBRS submission does, the sealed report's included.
        var offenses = (await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false)).Table;
        Assert.Equal(11, offenses.Total!.Cells.Single().Value);
    }

    /// <summary>
    /// Roadmap 1.12, D24: an agency that chose its beats has them where its outputs gave the ZIP code, by kind and code, on the blotter's rows
    /// and as the area table's columns. A report outside every beat prints no area, rather than the one area that would say it is outside them.
    /// </summary>
    [Fact]
    public async Task With_beats_chosen_the_blotter_and_the_area_table_give_the_beat_in_place_of_the_zip_code()
    {
        await BeatLayerAsync("Patrol beats", usable: true, firstPass: true, "Main,,1200,1299,Both,Austin,78701,11\nMaple,,4500,4599,Both,Austin,78702,2\n");
        var (start, occurred) = LastMonth();
        var main = await LocationAsync("1234", "Main", "78701");
        var maple = await LocationAsync("4521", "Maple", "78702");
        var oak = await LocationAsync("300", "Oak", "78702");
        var burglary = await IncidentAsync("26-917001", main, occurred, ("220", Plain()));
        await OpenAsync(burglary);
        var assault = await IncidentAsync("26-917002", maple, occurred, ("13A", Plain(weapon: "20")));
        await OpenAsync(assault);
        var outside = await IncidentAsync("26-917003", oak, occurred, ("13A", Plain(weapon: "20")));
        await OpenAsync(outside);
        var outsideTheft = await IncidentAsync("26-917004", oak, occurred, ("23H", Plain()));
        await OpenAsync(outsideTheft);
        var arrest = await ArrestAsync(await CreateNameAsync("BOUVIER", "JACQUELINE", new DateTime(1975, 5, 5)), "AR-17", main,
            [await ChargeAsync("22990001", "BURGLARY OF BUILDING", "220", OffenseLevel.StateJailFelony)], burglary);
        await AreaWorkerAsync();
        await SetAsync(ConfigurationKeys.PublicAreaLayer, AreaLayerKinds.Beat);

        var byBlock = await PrepareBlotterAsync(await ApprovedDateAsync(burglary));
        Assert.Equal(["1200 block of Main", "Beat 2", null, "300 block of Oak", "1200 block of Main"],
            new[] { burglary, assault, outside, outsideTheft, arrest }.Select(id => Row(byBlock, id).Printed.Where));
        const string explained = "The area is the agency's beat that the report's location was in on the day it happened, by the boundaries in force that " +
                                 "day or, for a day before there were any, the first there were.";
        Assert.Contains(explained, byBlock.Notes);

        await SetAsync(ConfigurationKeys.PublicLocationPrecision, ReportSettingValues.Area);
        var byArea = await PrepareBlotterAsync(await ApprovedDateAsync(burglary));
        Assert.Equal(["Beat 11", "Beat 2", null, null, "Beat 11"],
            new[] { burglary, assault, outside, outsideTheft, arrest }.Select(id => Row(byArea, id).Printed.Where));
        Assert.DoesNotContain("ZIP", PrintedText(byArea), StringComparison.Ordinal);

        await SetAsync(ConfigurationKeys.PublicLocationPrecision, ReportSettingValues.HundredBlock);
        var table = (await PrepareStatisticsAsync(PublicTables.OffensesByArea, PublicOutputs.Month, start)).Table;
        // The assault outside the beats has no place on the blotter, so it is not in the table; the theft has its block.
        Assert.Equal([("2", "Beat 2"), ("11", "Beat 11"), ("none", "No beat recorded"), ("total", "Total")], table.Columns.Select(c => (c.Key, c.Label)));
        Assert.Equal([1, 1, 1, 3], table.Total!.Cells.Select(c => c.Value));
        Assert.Contains(explained, table.Counting, StringComparison.Ordinal);
        Assert.DoesNotContain("ZIP", table.Counting, StringComparison.Ordinal);
        // The page that prepares it says the same before.
        Assert.Equal(table.Counting, (await TablesOfferedAsync()).Single(t => t.Key == PublicTables.OffensesByArea).Counting);
    }

    /// <summary>The ZIP code stands until the choice can be kept, and nothing an output says of it changes.</summary>
    [Theory]
    [InlineData("not chosen")]
    [InlineData("not marked as usable")]
    [InlineData("reports not gone over")]
    [InlineData("dated ahead")]
    [InlineData("two layers")]
    [InlineData("another kind")]
    public async Task Until_one_usable_layer_of_the_kind_is_ready_the_zip_code_is_given(string why)
    {
        const string lines = "Maple,,4500,4599,Both,Austin,78702,2\n";
        await BeatLayerAsync("Patrol beats", usable: why != "not marked as usable", firstPass: why != "reports not gone over", lines,
            on: why == "dated ahead" ? new(2099, 1, 1) : null);
        if (why == "two layers")
            await BeatLayerAsync("Night beats", usable: true, firstPass: true, lines);
        var (start, occurred) = LastMonth();
        var assault = await IncidentAsync("26-918001", await LocationAsync("4521", "Maple", "78702"), occurred, ("13A", Plain(weapon: "20")));
        await OpenAsync(assault);
        var date = await ApprovedDateAsync(assault);
        var before = await PrepareBlotterAsync(date);
        if (why != "not chosen")
            await SetAsync(ConfigurationKeys.PublicAreaLayer, why == "another kind" ? AreaLayerKinds.District : AreaLayerKinds.Beat);

        var blotter = await PrepareBlotterAsync(date);
        Assert.Equal("ZIP code 78702", Row(blotter, assault).Printed.Where);
        Assert.Equal(before.Notes, blotter.Notes);
        Assert.DoesNotContain(blotter.Notes, n => n.Contains("boundaries", StringComparison.Ordinal));
        var table = (await PrepareStatisticsAsync(PublicTables.OffensesByArea, PublicOutputs.Month, start)).Table;
        Assert.Equal(["ZIP code 78702", "No ZIP code recorded", "Total"], table.Columns.Select(c => c.Label));
        Assert.Contains("The area is the ZIP code of the report's location.", table.Counting, StringComparison.Ordinal);
        Assert.Equal(PublicTables.All, await TablesOfferedAsync());
    }

    /// <summary>A blotter prepared by ZIP code is not issued once the agency's outputs go by beats: it would not say what the agency chose.</summary>
    [Fact]
    public async Task A_blotter_prepared_before_beats_were_chosen_is_prepared_again()
    {
        await BeatLayerAsync("Patrol beats", usable: true, firstPass: true, "Maple,,4500,4599,Both,Austin,78702,2\n");
        var assault = await IncidentAsync("26-919001", await LocationAsync("4521", "Maple", "78702"), ("13A", Plain(weapon: "20")));
        await OpenAsync(assault);
        await AreaWorkerAsync();
        await TodaysApprovalsClosedAsync();
        var blotter = await PrepareBlotterAsync(await ApprovedDateAsync(assault));
        await SetAsync(ConfigurationKeys.PublicAreaLayer, AreaLayerKinds.Beat);
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new IssuePublicOutputCommand(blotter.Id, Guid.Parse(blotter.Version))));
        Assert.Equal(PublicOutputCodes.Changed, refused.Code);
    }

    /// <summary>
    /// What was issued cannot be recalled, so nothing is prepared or issued by beats while a beat it would print is being worked out again: after a
    /// report's place was corrected, for as long as the background job has not placed the report again, or a re-derive was asked for. By ZIP code none
    /// of it matters.
    /// </summary>
    [Fact]
    public async Task Nothing_is_issued_by_beats_while_the_reports_beats_are_being_worked_out()
    {
        await BeatLayerAsync("Patrol beats", usable: true, firstPass: true, "Maple,,4500,4599,Both,Austin,78702,2\n");
        var place = await LocationAsync("4521", "Maple", "78702");
        var elsewhere = await LocationAsync("300", "Oak", "78702");
        var assault = await IncidentAsync("26-920001", place, ("13A", Plain(weapon: "20")));
        await OpenAsync(assault);
        await AreaWorkerAsync();
        await TodaysApprovalsClosedAsync();
        var date = await ApprovedDateAsync(assault);
        await SetAsync(ConfigurationKeys.PublicAreaLayer, AreaLayerKinds.Beat);
        await SavedAsync(elsewhere);
        var blotter = await PrepareBlotterAsync(date);
        Assert.Equal("Beat 2", Row(blotter, assault).Printed.Where);

        await SavedAsync(place);
        await Assert.ThrowsAsync<ReportFactsBuildingException>(() => PrepareBlotterAsync(date));
        await Assert.ThrowsAsync<ReportFactsBuildingException>(IssueAsync);
        await SetAsync(ConfigurationKeys.PublicAreaLayer, ReportSettingValues.ZipArea);
        Assert.Equal("ZIP code 78702", Row(await PrepareBlotterAsync(date), assault).Printed.Where);
        await SetAsync(ConfigurationKeys.PublicAreaLayer, AreaLayerKinds.Beat);
        // The job fails, and its queue is empty all the same.
        await using (var db = CreateDb())
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER \"Fails\" BEFORE UPDATE ON \"ReportAreaStamps\" BEGIN SELECT RAISE(ABORT, 'no'); END;");
            await AreaWorkerAsync(fails: true);
            Assert.Empty(await db.AreaWorkQueue.ToListAsync());
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER \"Fails\";");
        }
        await Assert.ThrowsAsync<ReportFactsBuildingException>(IssueAsync);
        await AreaWorkerAsync();
        await FactsReadyAsync();
        blotter = await PrepareBlotterAsync(date);

        ActAs(UserA, AgencyA);
        await using (var db = CreateDb())
        {
            var layer = await db.AreaLayers.SingleAsync();
            await Send(new RederiveAreaStampsCommand(layer.Id, date.AddDays(-30), date, "A beat was drawn wrong."));
        }
        await Assert.ThrowsAsync<ReportFactsBuildingException>(IssueAsync);
        await AreaWorkerAsync();
        await FactsReadyAsync();
        await IssueAsync();

        // As a save of the location leaves it.
        async Task SavedAsync(Guid location)
        {
            await using var db = CreateDb();
            await db.Locations.Where(l => l.Id == location).ExecuteUpdateAsync(s => s.SetProperty(l => l.ContentVersion, Guid.NewGuid()));
            db.AreaWorkQueue.Add(new(JurisdictionId, location, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        async Task IssueAsync()
        {
            ActAs(UserB, AgencyA);
            ActInRole(RoleNames.Command);
            await Send(new IssuePublicOutputCommand(blotter.Id, Guid.Parse(blotter.Version)));
        }
    }

    /// <summary>A layer of beats by street, with boundaries in force, and the background job's passes over the agency's reports.</summary>
    private async Task BeatLayerAsync(string name, bool usable, bool firstPass, string lines, DateOnly? on = null)
    {
        var layer = (await Send(new CreateAreaLayerCommand(AreaLayerKinds.Beat, name, null, usable))).Id;
        var draft = await Send(new ImportAreaVersionCommand(layer, on ?? new(2020, 1, 1), "AddressRanges", "beats.csv",
            Encoding.UTF8.GetBytes("StreetName,StreetType,FromNumber,ToNumber,Side,City,Zip,AreaCode\n" + lines)));
        await Send(new ActivateAreaVersionCommand(layer, draft.Version.Id));
        if (firstPass)
            await AreaWorkerAsync();
    }

    private async Task AreaWorkerAsync(bool fails = false)
    {
        var (user, agency, permissions) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        await using (var db = CreateDb())
            Assert.Equal(fails, (await AreaWork.RunAsync(db, JurisdictionId, DateTime.UtcNow, new AreaWorkMemory(), default)).Failures.Count > 0);
        ActAs(user, agency);
        ActWith(permissions);
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 1), for a day whose blotter was issued: the area table counts what that blotter
    /// printed in full with a place, whatever happened since. A protection a report gains later never moves it out of a later
    /// table, which would tie the issued row to that protection; and a held row its preparer confirmed counts.
    /// </summary>
    [Fact]
    public async Task An_incident_an_issued_blotter_placed_stays_in_the_area_table_whatever_happens_to_it_later()
    {
        var (start, occurred) = LastMonth();
        var main = await LocationAsync("1234", "Main", "78701");
        var later = await IncidentAsync("26-916001", main, occurred, ("220", Plain()));
        await OpenAsync(later);
        var confirmed = await IncidentAsync("26-916002", main, occurred, ("220", Plain()));
        await LinkAsync(confirmed, await CreateNameAsync("NOBIRTH", "WITNESS", null), "Witness");
        await OpenAsync(confirmed);
        await TodaysApprovalsClosedAsync();
        var date = await ApprovedDateAsync(later);

        // Their day's blotter, the witness confirmed not under the age, prints both in full with a place, and is issued.
        var witness = Row(await PrepareBlotterAsync(date), confirmed).HeldPeople.Single().Key;
        var blotter = await PrepareBlotterAsync(date, [witness]);
        Assert.All(new[] { later, confirmed }, id => Assert.Equal((BlotterTreatment.Full, "1200 block of Main"),
            (Row(blotter, id).Treatment, Row(blotter, id).Printed.Where)));
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        await Send(new IssuePublicOutputCommand(blotter.Id, Guid.Parse(blotter.Version)));
        ActAs(UserA, AgencyA);
        ActWith(null);

        // Then one is restricted Sensitive, which today's blotter would leave out: the table still counts both.
        await RestrictAsync(later, RestrictableRecordTypes.Incident, RecordRestrictions.Sensitive);
        var table = (await PrepareStatisticsAsync(PublicTables.OffensesByArea, PublicOutputs.Month, start, closeTodaysBlotter: false)).Table;
        Assert.Equal(2, table.Rows.Single(r => r.Key == NibrsOffenseGroups.Property).Cells.Single(c => c.Column == "78701").Value);
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 1): for a day whose blotter was issued, the blotter in force decides. An
    /// incident it did not place stays out of the area table though the rules would place it now, and a correction that
    /// leaves an incident out takes it out of the table too.
    /// </summary>
    [Fact]
    public async Task An_incident_the_blotter_in_force_did_not_place_is_not_in_the_area_table()
    {
        var (start, occurred) = LastMonth();
        var main = await LocationAsync("1234", "Main", "78701");
        var dropped = await IncidentAsync("26-917001", main, occurred, ("220", Plain()));
        await OpenAsync(dropped);
        var corrected = await IncidentAsync("26-917002", main, occurred, ("220", Plain()));
        await OpenAsync(corrected);
        await TodaysApprovalsClosedAsync();
        // Restricted after the day is closed: that save stamps the record's restrictions again.
        await RestrictAsync(dropped, RestrictableRecordTypes.Incident, RecordRestrictions.Internal);
        var date = await ApprovedDateAsync(corrected);

        // The blotter drops the Internal one and prints the other in full with a place; issued.
        var first = await PrepareBlotterAsync(date);
        Assert.DoesNotContain(first.Rows, r => r.RecordId == dropped);
        Assert.Equal(BlotterTreatment.Full, Row(first, corrected).Treatment);
        await IssueBlotterAsync(first);
        // The other is then restricted Sensitive, and a correction that leaves it out is issued.
        await RestrictAsync(corrected, RestrictableRecordTypes.Incident, RecordRestrictions.Sensitive);
        var correction = await PrepareBlotterAsync(date);
        Assert.DoesNotContain(correction.Rows, r => r.RecordId == corrected);
        await IssueBlotterAsync(correction);
        // And the Internal restriction is lifted, so today's blotter would place the first.
        await using (var db = CreateDb())
            await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => r.RecordId == dropped).ExecuteDeleteAsync();

        var table = (await PrepareStatisticsAsync(PublicTables.OffensesByArea, PublicOutputs.Month, start, closeTodaysBlotter: false)).Table;

        Assert.Equal(0, table.Total!.Cells.Single(c => c.Column == "total").Value);
        Assert.DoesNotContain(table.Columns, c => c.Key == "78701");
    }

    /// <summary>Issues a prepared blotter as another Command user (the agency's separation).</summary>
    private async Task IssueBlotterAsync(PreparedBlotterDto blotter)
    {
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        try
        {
            await Send(new IssuePublicOutputCommand(blotter.Id, Guid.Parse(blotter.Version)));
        }
        finally
        {
            ActAs(UserA, AgencyA);
            ActWith(null);
        }
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 5): of a record the preparer cannot open, the refusal says only that a record of
    /// the period is not finished yet: not what kind, and not that it left Draft today.
    /// </summary>
    [Fact]
    public async Task For_a_record_the_preparer_cannot_open_the_refusal_says_only_that_a_record_is_not_finished()
    {
        var (start, occurred) = LastMonth();
        // A preparer who does not hold restricted.internal, so an Internal record nobody granted them stays hidden.
        var preparer = RolePermissions.For(RoleNames.Command).Where(p => p != Permissions.RestrictedInternal).ToHashSet(StringComparer.Ordinal);
        var hidden = await IncidentAsync("26-965001", null, occurred, ("220", Plain()));
        await HiddenFromEveryoneAsync(hidden, RestrictableRecordTypes.Incident);

        var draft = await PeriodOpenAsync(PublicTables.OffensesByMonth, start, preparer);
        Assert.Contains("a record of it is not finished yet", draft.Message);
        foreach (var never in new[] { "report", "draft", "approved today", "arrest", "26-965001" })
            Assert.DoesNotContain(never, draft.Message, StringComparison.OrdinalIgnoreCase);
        // Someone who can open it is told what it is.
        Assert.Contains("has not left draft", (await PeriodOpenAsync(PublicTables.OffensesByMonth, start)).Message);

        // Approved today, it says the same words: not that it left Draft today.
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == hidden);
            incident.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }
        // The save stamps its restrictions and grants again, as a real approval would; hidden again as before.
        await HiddenFromEveryoneAsync(hidden, RestrictableRecordTypes.Incident);
        Assert.Equal(draft.Message, (await PeriodOpenAsync(PublicTables.OffensesByMonth, start, preparer)).Message);
        await TodaysApprovalsClosedAsync();
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);

        // Beside a draft the preparer can open, that one is described and the other is still only a record.
        await IncidentAsync("26-965002", null, occurred, ("220", Plain()));
        var other = await IncidentAsync("26-965003", null, occurred, ("220", Plain()));
        await HiddenFromEveryoneAsync(other, RestrictableRecordTypes.Incident);
        var mixed = await PeriodOpenAsync(PublicTables.OffensesByMonth, start, preparer);
        Assert.Contains("has not left draft", mixed.Message);
        Assert.Contains("a record of it is not finished yet", mixed.Message);

        // An arrest the preparer cannot open holds a table of arrests open in the same words.
        var arrest = await ArrestAsync(await CreateNameAsync("HIDDEN", "ARRESTEE", new DateTime(1980, 1, 1)), "AR-965001", null,
            [await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor)], arrestedAt: occurred);
        await using (var db = CreateDb())
            await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrest).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, RecordStatus.Draft));
        await HiddenFromEveryoneAsync(arrest, RestrictableRecordTypes.Arrest);
        var arrests = await PeriodOpenAsync(PublicTables.ArrestsByMonth, start, preparer);
        Assert.Contains("a record of it is not finished yet", arrests.Message);
        Assert.DoesNotContain("arrest", arrests.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("an arrest made in it is still a draft", (await PeriodOpenAsync(PublicTables.ArrestsByMonth, start)).Message);
    }

    /// <summary>Restricted Internal, with no one's grant to it: a user without restricted.internal cannot open it.</summary>
    private async Task HiddenFromEveryoneAsync(Guid recordId, string type)
    {
        await RestrictAsync(recordId, type, RecordRestrictions.Internal);
        await using var db = CreateDb();
        await db.Set<RecordAccessGrant>().IgnoreQueryFilters().Where(g => g.RecordId == recordId).ExecuteDeleteAsync();
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 3): the victim tables of a year print the same total, so it is withheld in all
    /// of them when one needs it withheld, with a figure withheld too where the figures would add up to it.
    /// </summary>
    [Fact]
    public async Task The_victim_tables_of_a_year_withhold_their_shared_total_together()
    {
        var year = PublicOutputRulesToday().Year - 1;
        var occurred = new DateTime(year, 6, 15, 14, 0, 0);
        await VictimAsync("26-930000", occurred, "M", age: "09");
        for (var i = 1; i < 6; i++)
            await VictimAsync($"26-93000{i}", occurred, "M");
        var start = new DateOnly(year, 1, 1);

        // By age: one victim under 10 and five aged 30. Withholding the five leaves 1 and 5 as the only way to make 6, so the
        // total is withheld.
        var byAge = await PrepareStatisticsAsync(PublicTables.VictimsByAge, PublicOutputs.Year, start);
        Assert.NotEqual(PublicSuppression.None, byAge.Table.Total!.Cells.Single().Suppression);
        // By sex: six males, nothing small; but the same total, so it is withheld here too, and so is the six that would add up to it.
        var bySex = await PrepareStatisticsAsync(PublicTables.VictimsBySex, PublicOutputs.Year, start, closeTodaysBlotter: false);
        Assert.Equal((null, PublicSuppression.Complementary), (bySex.Table.Total!.Cells.Single().Value, bySex.Table.Total!.Cells.Single().Suppression));
        Assert.Equal((null, PublicSuppression.Complementary), (Cell(bySex.Table, "M").Value, Cell(bySex.Table, "M").Suppression));
        Assert.Equal(0, Cell(bySex.Table, "F").Value);
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 3): a total another victim table of the year printed is known, so a table
    /// that would have withheld it protects its figures without it, and where they would still give a figure back, none is
    /// marked "fewer than".
    /// </summary>
    [Fact]
    public async Task A_victim_total_another_table_of_the_year_printed_protects_nothing()
    {
        var year = PublicOutputRulesToday().Year - 1;
        var occurred = new DateTime(year, 6, 15, 14, 0, 0);
        var first = await VictimAsync("26-940000", occurred, "M");
        for (var i = 1; i < 6; i++)
            await VictimAsync($"26-94000{i}", occurred, "M");
        var start = new DateOnly(year, 1, 1);
        // Six male victims aged 30: nothing is small, so the table by sex prints the total, and is issued.
        var bySex = await PrepareStatisticsAsync(PublicTables.VictimsBySex, PublicOutputs.Year, start);
        Assert.Equal((6, PublicSuppression.None), (bySex.Table.Total!.Cells.Single().Value, bySex.Table.Total.Cells.Single().Suppression));
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        await Send(new IssuePublicOutputCommand(bySex.Id, Guid.Parse(bySex.Version)));
        ActAs(UserA, AgencyA);
        ActWith(null);

        // One victim turns out to have been nine: the same six victims, so the same total the issued table printed. By age,
        // "fewer than 5" under 10 beside a withheld five could only be 1 and 5, so neither is marked.
        await Send(new AcquireIncidentLockCommand(first.Incident));
        await Send(new SaveIncidentVictimCommand(first.Incident, first.Victim,
            new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["13B"], Age = "09", Sex = "M", Race = "W" }));
        var byAge = (await PrepareStatisticsAsync(PublicTables.VictimsByAge, PublicOutputs.Year, start)).Table;

        Assert.Equal((null, PublicSuppression.Complementary), (Cell(byAge, ReportAgeBands.Under10).Value, Cell(byAge, ReportAgeBands.Under10).Suppression));
        Assert.DoesNotContain(byAge.Rows, r => r.Cells.Single().Suppression == PublicSuppression.Small);
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 3): a total an earlier issue of another victim table withheld stays withheld,
    /// though no table needs it withheld now, or that issue's small figure would come back.
    /// </summary>
    [Fact]
    public async Task A_victim_total_an_earlier_issue_of_another_table_withheld_stays_withheld()
    {
        var year = PublicOutputRulesToday().Year - 1;
        var occurred = new DateTime(year, 6, 15, 14, 0, 0);
        await VictimAsync("26-950000", occurred, "M", age: "09");
        var adults = new List<(Guid Incident, Guid Victim)>();
        for (var i = 1; i < 6; i++)
            adults.Add(await VictimAsync($"26-95000{i}", occurred, "M"));
        var start = new DateOnly(year, 1, 1);
        // By age: under 10 "fewer than 5" and the five withheld, so the total (6) is withheld; issued.
        var byAge = await PrepareStatisticsAsync(PublicTables.VictimsByAge, PublicOutputs.Year, start);
        Assert.NotEqual(PublicSuppression.None, byAge.Table.Total!.Cells.Single().Suppression);
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        await Send(new IssuePublicOutputCommand(byAge.Id, Guid.Parse(byAge.Version)));
        ActAs(UserA, AgencyA);
        ActWith(null);

        // One adult was in fact 45: by age now 1, 4 and 1, which needs no total withheld. The six males by sex would print
        // the 6, and with the issued table give its "fewer than 5" back as 1: the total stays withheld, and so does the six.
        await Send(new AcquireIncidentLockCommand(adults[0].Incident));
        await Send(new SaveIncidentVictimCommand(adults[0].Incident, adults[0].Victim,
            new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["13B"], Age = "45", Sex = "M", Race = "W" }));
        var bySex = (await PrepareStatisticsAsync(PublicTables.VictimsBySex, PublicOutputs.Year, start)).Table;

        Assert.Equal((null, PublicSuppression.Complementary), (bySex.Total!.Cells.Single().Value, bySex.Total.Cells.Single().Suppression));
        Assert.Equal(PublicSuppression.Complementary, Cell(bySex, "M").Suppression);
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 3): the year's arrests table prints the apprehensions' total, so the arrest
    /// demographic tables never rely on withholding it. Six apprehensions, one a juvenile's: "fewer than 5" with the adults
    /// withheld would give the one back against that total, so neither figure is marked "fewer than".
    /// </summary>
    [Fact]
    public async Task A_juvenile_figure_the_arrests_tables_total_would_give_back_is_not_marked_fewer_than()
    {
        var year = PublicOutputRulesToday().Year - 1;
        var at = new DateTime(year, 6, 15, 14, 0, 0);
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        for (var i = 0; i < 5; i++)
            await ArrestAsync(await CreateNameAsync("ADULT" + i, "ARRESTEE", new DateTime(1980, 1, 1)), $"AR-Z{i}", null, [theft], arrestedAt: at.AddDays(i));
        var young = await ArrestAsync(await CreateNameAsync("NOBIRTH", "YOUTH", null), "AR-Z9", null, [theft], arrestedAt: at.AddDays(9));
        await Send(new AcquireArrestLockCommand(young));
        await Send(new UpdateArrestNibrsCommand(young, new NibrsArresteeDetails { Age = "15" }));
        var start = new DateOnly(year, 1, 1);

        var byMonth = (await PrepareStatisticsAsync(PublicTables.ArrestsByMonth, PublicOutputs.Year, start)).Table;
        Assert.Equal(6, byMonth.Total!.Cells.Single(c => c.Column == "total").Value);
        var byAge = (await PrepareStatisticsAsync(PublicTables.ArrestsByAge, PublicOutputs.Year, start, closeTodaysBlotter: false)).Table;

        Assert.Equal((null, PublicSuppression.Complementary), (Cell(byAge, "juvenile").Value, Cell(byAge, "juvenile").Suppression));
        Assert.Equal((null, PublicSuppression.Complementary), (Cell(byAge, "adult").Value, Cell(byAge, "adult").Suppression));
        // The total is the arrests table's, so withholding it here protects nothing (the figures were protected without it);
        // it is withheld all the same, in case the arrests table is never issued.
        Assert.Equal(PublicSuppression.Complementary, byAge.Total!.Cells.Single().Suppression);
    }

    [Fact]
    public async Task A_demographic_table_suppresses_small_figures_and_their_complement_and_a_corrected_reissue_gives_none_back()
    {
        var year = PublicOutputRulesToday().Year - 1;
        var occurred = new DateTime(year, 6, 15, 14, 0, 0);
        for (var i = 0; i < 3; i++)
            await VictimAsync($"26-92000{i}", occurred, "F");
        for (var i = 0; i < 7; i++)
            await VictimAsync($"26-92100{i}", occurred, "M");

        var first = await PrepareStatisticsAsync(PublicTables.VictimsBySex, PublicOutputs.Year, new DateOnly(year, 1, 1));
        var female = Cell(first.Table, "F");
        Assert.Equal((null, PublicSuppression.Small, "fewer than 5"), (female.Value, female.Suppression, female.Shown));
        // The only other figure above zero is withheld, or the total less it would give the three back.
        Assert.Equal((null, PublicSuppression.Complementary), (Cell(first.Table, "M").Value, Cell(first.Table, "M").Suppression));
        Assert.Equal(0, Cell(first.Table, "U").Value);
        Assert.Equal(10, first.Table.Total!.Cells.Single().Value);
        Assert.Equal(2, first.GetAuditReportSummary().CellsSuppressed);

        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        await Send(new IssuePublicOutputCommand(first.Id, Guid.Parse(first.Version)));
        await using (var db = CreateDb())
        {
            var cells = await db.IssuedPublicOutputs.AsNoTracking().Where(o => o.PreparedOutputId == first.Id).SelectMany(o => o.Cells).ToListAsync();
            Assert.Contains(cells, c => c.RowKey == "F" && c.Value == 3 && c.Suppressed);
            Assert.Contains(cells, c => c.RowKey == "M" && c.Value == 7 && c.Suppressed);
        }

        // Two more female victims are found: shown as 5, the correction less the first issue would give the three back. The
        // figures the first issue withheld stay withheld.
        ActAs(UserA, AgencyA);
        ActWith(null);
        await VictimAsync("26-922001", occurred, "F");
        await VictimAsync("26-922002", occurred, "F");
        var corrected = await PrepareStatisticsAsync(PublicTables.VictimsBySex, PublicOutputs.Year, new DateOnly(year, 1, 1));
        Assert.Equal(PublicSuppression.Complementary, Cell(corrected.Table, "F").Suppression);
        Assert.Equal(PublicSuppression.Complementary, Cell(corrected.Table, "M").Suppression);
        Assert.Null(Cell(corrected.Table, "F").Value);
        Assert.Equal(12, corrected.Table.Total!.Cells.Single().Value);
    }

    /// <summary>
    /// The small-lines follow-up (spec 1.21, D43, "A reader who knows the rules"): four victims of four races printed four
    /// "fewer than 5" figures and a "fewer than 5" total, which give each back as 1.
    /// </summary>
    [Fact]
    public async Task Four_victims_of_four_races_print_no_figure_of_the_race_table()
    {
        var year = PublicOutputRulesToday().Year - 1;
        var occurred = new DateTime(year, 6, 15, 14, 0, 0);
        string[] races = ["W", "B", "I", "A"];
        for (var i = 0; i < races.Length; i++)
            await VictimAsync($"26-94000{i}", occurred, "M", race: races[i]);

        var byRace = await PrepareStatisticsAsync(PublicTables.VictimsByRace, PublicOutputs.Year, new DateOnly(year, 1, 1));
        // Every figure withheld, none "fewer than", so the reader cannot tell which races, nor how many of each.
        Assert.All(byRace.Table.Rows, r => Assert.Equal((null, PublicSuppression.Complementary), (r.Cells.Single().Value, r.Cells.Single().Suppression)));
        var total = byRace.Table.Total!.Cells.Single();
        Assert.Equal((null, PublicSuppression.Small, "fewer than 5"), (total.Value, total.Suppression, total.Shown));
    }

    /// <summary>
    /// A victims line withheld whole although its total is not under the minimum: one male and five female victims. Withholding
    /// the 5 beside "fewer than 5" leaves the reader only 1 and 5, so the sex table withholds every figure and its total, and
    /// the race table, which prints the same total, withholds it too (ruling 3) and a figure beside it.
    /// </summary>
    [Fact]
    public async Task A_victims_line_withheld_whole_withholds_the_years_victim_total_in_the_other_tables()
    {
        var year = PublicOutputRulesToday().Year - 1;
        var occurred = new DateTime(year, 6, 15, 14, 0, 0);
        await VictimAsync("26-950000", occurred, "M");
        for (var i = 0; i < 5; i++)
            await VictimAsync($"26-95100{i}", occurred, "F");

        var bySex = await PrepareStatisticsAsync(PublicTables.VictimsBySex, PublicOutputs.Year, new DateOnly(year, 1, 1));
        Assert.All(bySex.Table.Rows, r => Assert.Equal((null, PublicSuppression.Complementary), (r.Cells.Single().Value, r.Cells.Single().Suppression)));
        Assert.Equal((null, PublicSuppression.Complementary), (bySex.Table.Total!.Cells.Single().Value, bySex.Table.Total.Cells.Single().Suppression));

        var byRace = await PrepareStatisticsAsync(PublicTables.VictimsByRace, PublicOutputs.Year, new DateOnly(year, 1, 1));
        Assert.Equal((null, PublicSuppression.Complementary), (byRace.Table.Total!.Cells.Single().Value, byRace.Table.Total.Cells.Single().Suppression));
        // All six are White: printed, that figure would be the total. The first figure is withheld.
        Assert.Equal((null, PublicSuppression.Complementary), (Cell(byRace.Table, "W").Value, Cell(byRace.Table, "W").Suppression));
    }

    /// <summary>
    /// The larger complement (spec 1.21, D43, the owner's decision of 7 December 2026): eight White, five Black, five American
    /// Indian and four Asian victims. Withholding the Black 5 beside "fewer than 5" told a reader it was at most the American
    /// Indian 5 printed after it, so 5, and the Asian figure 4: the race line was withheld whole, and by ruling 3 so was the
    /// year's victim total in all four victim tables. The 8 is withheld in its place, and every victim table prints the total.
    /// </summary>
    [Fact]
    public async Task A_larger_complement_keeps_the_years_victim_total_in_all_four_victim_tables()
    {
        var year = PublicOutputRulesToday().Year - 1;
        var occurred = new DateTime(year, 6, 15, 14, 0, 0);
        var number = 0;
        foreach (var (race, count) in new[] { ("W", 8), ("B", 5), ("I", 5), ("A", 4) })
            for (var i = 0; i < count; i++)
                await VictimAsync($"26-97{number++:D4}", occurred, "M", race: race);

        foreach (var table in PublicTables.VictimTables)
        {
            var prepared = await PrepareStatisticsAsync(table, PublicOutputs.Year, new DateOnly(year, 1, 1));
            Assert.Equal((22, PublicSuppression.None), (prepared.Table.Total!.Cells.Single().Value, prepared.Table.Total.Cells.Single().Suppression));
            if (table != PublicTables.VictimsByRace)
                continue;
            Assert.Equal((null, PublicSuppression.Complementary), (Cell(prepared.Table, "W").Value, Cell(prepared.Table, "W").Suppression));
            Assert.Equal((5, 5), (Cell(prepared.Table, "B").Value, Cell(prepared.Table, "I").Value));
            Assert.Equal((null, PublicSuppression.Small), (Cell(prepared.Table, "A").Value, Cell(prepared.Table, "A").Suppression));
        }
    }

    [Fact]
    public async Task A_correction_that_makes_a_figure_small_withholds_the_line_when_the_figures_the_earlier_issue_printed_would_give_it()
    {
        var year = PublicOutputRulesToday().Year - 1;
        var occurred = new DateTime(year, 6, 15, 14, 0, 0);
        for (var i = 0; i < 6; i++)
            await VictimAsync($"26-93000{i}", occurred, "M");
        for (var i = 0; i < 5; i++)
            await VictimAsync($"26-93100{i}", occurred, "F");

        var first = await PrepareStatisticsAsync(PublicTables.VictimsBySex, PublicOutputs.Year, new DateOnly(year, 1, 1));
        Assert.Equal((6, 5, 0, 11), (Cell(first.Table, "M").Value, Cell(first.Table, "F").Value, Cell(first.Table, "U").Value,
            first.Table.Total!.Cells.Single().Value));
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        await Send(new IssuePublicOutputCommand(first.Id, Guid.Parse(first.Version)));

        // A victim of unknown sex is added. The total less the 6 and 5 the first issue printed would give the 1 back, and
        // nothing else changed to withhold in its place: the line is withheld whole (every figure as withheld, none as
        // "fewer than"), and so is the total.
        ActAs(UserA, AgencyA);
        ActWith(null);
        await VictimAsync("26-932001", occurred, "U");
        var corrected = await PrepareStatisticsAsync(PublicTables.VictimsBySex, PublicOutputs.Year, new DateOnly(year, 1, 1));
        Assert.All(corrected.Table.Rows, r => Assert.Equal((null, PublicSuppression.Complementary), (r.Cells.Single().Value, r.Cells.Single().Suppression)));
        var total = corrected.Table.Total!.Cells.Single();
        Assert.NotEqual(PublicSuppression.None, total.Suppression);
        Assert.Null(total.Value);
    }

    [Fact]
    public async Task The_juvenile_arrest_total_counts_an_arrestee_the_nibrs_segment_gives_as_a_juvenile()
    {
        var year = PublicOutputRulesToday().Year - 1;
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        var arrest = await ArrestAsync(await CreateNameAsync("NOBIRTH", "DATE", null), "AR-Y1", null, [theft], arrestedAt: new DateTime(year, 6, 15, 14, 0, 0));
        await Send(new AcquireArrestLockCommand(arrest));
        await Send(new UpdateArrestNibrsCommand(arrest, new NibrsArresteeDetails { Age = "15" }));

        var prepared = await PrepareStatisticsAsync(PublicTables.ArrestsByAge, PublicOutputs.Year, new DateOnly(year, 1, 1));

        // One arrest is a line under the minimum, so nothing prints; what was counted is stored with the prepared output.
        await using var db = CreateDb();
        var json = await db.PreparedPublicOutputs.Where(p => p.Id == prepared.Id).Select(p => p.ContentJson).SingleAsync();
        var content = PublicOutputContent.Deserialize<PublicTableContent>(json);
        Assert.Equal(1, content.Rows.Single(r => r.Key == "juvenile").Cells.Single().Value);
        Assert.Equal(0, content.Rows.Single(r => r.Key == "adult").Cells.Single().Value);
    }

    [Fact]
    public async Task Public_arrest_tables_count_apprehensions_one_person_on_one_day()
    {
        var (start, occurred) = LastMonth();
        var robbery = await ChargeAsync("13990001", "ROBBERY", "120", OffenseLevel.SecondDegreeFelony);
        var theft = await ChargeAsync("23990001", "THEFT", "23H", OffenseLevel.ClassBMisdemeanor);
        var person = await CreateNameAsync("TWICE", "TAKEN", new DateTime(1980, 1, 1));
        await ArrestAsync(person, "AR-A1", null, [robbery], arrestedAt: occurred);
        await ArrestAsync(person, "AR-A2", null, [theft], arrestedAt: occurred.AddHours(2));
        await ArrestAsync(await CreateNameAsync("ONCE", "TAKEN", new DateTime(1981, 1, 1)), "AR-A3", null, [theft], arrestedAt: occurred);

        var table = (await PrepareStatisticsAsync(PublicTables.ArrestsByMonth, PublicOutputs.Month, start)).Table;

        Assert.Equal(1, table.Rows.Single(r => r.Key == NibrsOffenseGroups.Violent).Cells.Single().Value);
        Assert.Equal(1, table.Rows.Single(r => r.Key == NibrsOffenseGroups.Property).Cells.Single().Value);
        Assert.Equal(2, table.Total!.Cells.Single().Value);
    }

    [Fact]
    public async Task A_record_with_a_restriction_the_public_rules_do_not_know_refuses_public_statistics()
    {
        var (start, occurred) = LastMonth();
        var incident = await IncidentAsync("26-930001", null, occurred, ("220", Plain()));
        await OpenAsync(incident);
        await RestrictAsync(incident, RestrictableRecordTypes.Incident, (RecordRestrictions)(1 << 20));

        await Assert.ThrowsAsync<UnclassifiedRestrictionException>(() => PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start));
    }

    [Fact]
    public async Task Public_statistics_are_issued_only_for_a_calendar_period_that_has_ended()
    {
        var today = PublicOutputRulesToday();
        await FactsReadyAsync();
        ActInRole(RoleNames.Command);

        var current = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new PreparePublicStatisticsCommand(PublicTables.OffensesByMonth, PublicOutputs.Month, new DateOnly(today.Year, today.Month, 1))));
        Assert.Equal("public-output.period", current.Code);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new PreparePublicStatisticsCommand(PublicTables.VictimsBySex, PublicOutputs.Month, new DateOnly(today.Year - 1, 1, 1))));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new PreparePublicStatisticsCommand(PublicTables.OffensesByMonth, PublicOutputs.Month, new DateOnly(today.Year - 1, 1, 2))));
    }

    // ---------------------------------------------------------------------------------------------
    // The owner's rulings of 4 December (spec 1.21, "Owner's rulings (4 December 2026)")
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_public_table_is_prepared_and_issued_only_once_every_blotter_of_its_period_has_closed()
    {
        var (start, occurred) = LastMonth();
        var burglary = await IncidentAsync("26-960001", null, occurred, ("220", Plain()));
        await OpenAsync(burglary);

        // Approved today, the burglary is on today's blotter, which closes only when the agency's day ends: every table that
        // reads reports waits; a table of arrests alone does not.
        var today = await PeriodOpenAsync(PublicTables.OffensesByMonth, start);
        Assert.Contains("approved today", today.Message);
        await PeriodOpenAsync(PublicTables.OffensesByArea, start);
        await PeriodOpenAsync(PublicTables.ClearancesByCategory, start);
        await PrepareStatisticsAsync(PublicTables.ArrestsByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);

        // A day later its blotter has closed. A draft of another month holds nothing open.
        await TodaysApprovalsClosedAsync();
        await IncidentAsync("26-960002", null, occurred.AddMonths(-1), ("13B", Plain(weapon: "40")));
        var prepared = await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);
        Assert.Equal(1, prepared.Table.Total!.Cells.Single().Value);

        // A late report of the period is begun: a draft, restricted Internal, so its preparer cannot open it and it will never
        // be on a blotter. Read to decide, it holds the period open, and the refusal says neither how many nor which.
        var late = await IncidentAsync("26-960003", null, occurred.AddDays(5), ("13B", Plain(weapon: "40")));
        await RestrictAsync(late, RestrictableRecordTypes.Incident, RecordRestrictions.Internal);
        var draft = await PeriodOpenAsync(PublicTables.OffensesByMonth, start);
        Assert.Contains("has not left draft", draft.Message);
        Assert.DoesNotContain("26-960003", draft.Message);
        // The table prepared before it is not issued either, though it would build the same: a draft has no figures yet.
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Command);
        var issue = await Assert.ThrowsAsync<DomainException>(() => Send(new IssuePublicOutputCommand(prepared.Id, Guid.Parse(prepared.Version))));
        Assert.Equal(PublicOutputCodes.PeriodOpen, issue.Code);
        ActAs(UserA, AgencyA);
        ActWith(null);

        // Approved, the late report is on today's blotter until the day ends; then the period has closed again.
        await OpenAsync(late);
        Assert.Contains("approved today", (await PeriodOpenAsync(PublicTables.OffensesByMonth, start)).Message);
        await TodaysApprovalsClosedAsync();
        Assert.Equal(2, (await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false))
            .Table.Total!.Cells.Single().Value);

        // An arrest made in the period that is still a draft holds the tables of arrests open, never a table of reports alone.
        await Send(new CreateArrestCommand(await CreateNameAsync("LATER", "ENTERED", new DateTime(1980, 1, 1)), occurred, [], "AR-960001"));
        Assert.Contains("an arrest made in it is still a draft", (await PeriodOpenAsync(PublicTables.ArrestsByMonth, start)).Message);
        await PeriodOpenAsync(PublicTables.ClearancesByCategory, start);
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);
    }

    [Fact]
    public async Task What_holds_a_period_open_is_read_at_each_records_own_date_and_a_deleted_draft_holds_nothing()
    {
        var (start, occurred) = LastMonth();
        var end = start.AddMonths(1).AddDays(-1);

        // A draft at 23:30 on the period's last day in the agency's zone, already the next day in UTC, holds the period open.
        var lastNight = await IncidentAsync("26-962001", null, end.ToDateTime(new TimeOnly(23, 30)), ("220", Plain()));
        Assert.Contains("has not left draft", (await PeriodOpenAsync(PublicTables.OffensesByMonth, start)).Message);
        // Deleted, it holds nothing; and one at 23:30 the evening before the period starts is the month before's.
        await StampAsync(lastNight, u => u.SetProperty(i => i.IsDeleted, true));
        await IncidentAsync("26-962002", null, start.AddDays(-1).ToDateTime(new TimeOnly(23, 30)), ("220", Plain()));
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);

        // A draft whose occurrence is not known counts by the agency-local date it was entered (D3).
        var undated = await CreateIncidentAsync(open: false, number: "26-962003");
        await StampAsync(undated, u => u.SetProperty(i => i.CreatedAt, TimeZoneInfo.ConvertTimeToUtc(occurred, Zone)));
        Assert.Contains("has not left draft", (await PeriodOpenAsync(PublicTables.OffensesByMonth, start)).Message);
        await StampAsync(undated, u => u.SetProperty(i => i.IsDeleted, true));

        // Post-MVP item 2: with a report time, by the day it was reported, not entered. Reported in the period and entered
        // after it, it holds the period; reported the month before and entered in the period, it does not.
        var afterPeriod = TimeZoneInfo.ConvertTimeToUtc(start.AddMonths(1).ToDateTime(new TimeOnly(0, 30)), Zone);
        var reported = await CreateIncidentAsync(open: false, number: "26-962005");
        await StampAsync(reported, u => u
            .SetProperty(i => i.CreatedAt, afterPeriod)
            .SetProperty(i => i.ReportedOnUtc, (DateTime?)TimeZoneInfo.ConvertTimeToUtc(occurred, Zone)));
        Assert.Contains("has not left draft", (await PeriodOpenAsync(PublicTables.OffensesByMonth, start)).Message);
        await StampAsync(reported, u => u
            .SetProperty(i => i.CreatedAt, TimeZoneInfo.ConvertTimeToUtc(occurred, Zone))
            .SetProperty(i => i.ReportedOnUtc, (DateTime?)TimeZoneInfo.ConvertTimeToUtc(occurred.AddMonths(-1), Zone)));
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);
        await StampAsync(reported, u => u.SetProperty(i => i.IsDeleted, true));
        // The database's first cut reads the same date: one reported three months ago and entered last month, weeks past
        // the margin around that earlier period, still holds it.
        var earlier = start.AddMonths(-2);
        var lateEntry = await CreateIncidentAsync(open: false, number: "26-962006");
        await StampAsync(lateEntry, u => u
            .SetProperty(i => i.CreatedAt, TimeZoneInfo.ConvertTimeToUtc(occurred, Zone))
            .SetProperty(i => i.ReportedOnUtc, (DateTime?)TimeZoneInfo.ConvertTimeToUtc(earlier.ToDateTime(new TimeOnly(14, 0)).AddDays(9), Zone)));
        Assert.Contains("has not left draft", (await PeriodOpenAsync(PublicTables.OffensesByMonth, earlier)).Message);
        await StampAsync(lateEntry, u => u.SetProperty(i => i.IsDeleted, true));
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, earlier, closeTodaysBlotter: false);

        // A draft of the month before, cleared exceptionally in the period: the clearance table waits for it, the offenses
        // table does not.
        var cleared = await IncidentAsync("26-962004", null, occurred.AddMonths(-1), ("220", Plain()));
        await StampAsync(cleared, u => u.SetProperty(i => i.ExceptionalClearanceDate, DateOnly.FromDateTime(occurred)));
        Assert.Contains("counts as cleared in this one has not left draft", (await PeriodOpenAsync(PublicTables.ClearancesByCategory, start)).Message);
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);
    }

    [Fact]
    public async Task The_clearance_table_waits_for_a_report_of_an_earlier_period_it_counts_as_cleared_in_this_one()
    {
        var (start, occurred) = LastMonth();
        // A report of the month before, cleared by an arrest made in the period, and approved today: the clearance table
        // counts it as cleared in the period while it is on today's blotter; a table of the period's offenses does not count it.
        var earlier = await IncidentAsync("26-961001", null, occurred.AddMonths(-1), ("13B", Plain(weapon: "40")));
        await OpenAsync(earlier);
        await ArrestAsync(await CreateNameAsync("CLEARED", "LATER", new DateTime(1980, 1, 1)), "AR-961001", null, [], earlier, occurred);

        Assert.Contains("approved today", (await PeriodOpenAsync(PublicTables.ClearancesByCategory, start)).Message);
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);

        // A day later its blotter has closed.
        await TodaysApprovalsClosedAsync();
        await PrepareStatisticsAsync(PublicTables.ClearancesByCategory, PublicOutputs.Month, start, closeTodaysBlotter: false);

        // A report of the month before still in Draft, reported as its arrestee's by an arrest made in the period: once out of
        // Draft the clearance table counts it as cleared in the period, so the period waits for it; the offenses table does not.
        var draft = await IncidentAsync("26-961002", null, occurred.AddMonths(-1), ("13B", Plain(weapon: "40")));
        await ArrestAsync(await CreateNameAsync("CLEARED", "DRAFT", new DateTime(1980, 1, 1)), "AR-961002", null, [], draft, occurred);
        Assert.Contains("counts as cleared in this one has not left draft", (await PeriodOpenAsync(PublicTables.ClearancesByCategory, start)).Message);
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);
    }

    [Fact]
    public async Task The_clearance_table_also_waits_for_a_report_cleared_exceptionally_or_by_a_citation_in_its_period()
    {
        var (start, occurred) = LastMonth();

        // A report of the month before, cleared exceptionally in the period and approved today: the clearance table counts it
        // as cleared in the period while it is on today's blotter. The offenses table does not count it, and the refusal says
        // to wait for tomorrow, not to finish a draft.
        var exceptional = await IncidentAsync("26-963001", null, occurred.AddMonths(-1), ("220", Plain()));
        await StampAsync(exceptional, u => u.SetProperty(i => i.ExceptionalClearanceDate, DateOnly.FromDateTime(occurred)));
        await OpenAsync(exceptional);
        var today = await PeriodOpenAsync(PublicTables.ClearancesByCategory, start);
        Assert.Contains("approved today", today.Message);
        Assert.Contains("tomorrow", today.Message);
        Assert.DoesNotContain("draft is finished", today.Message);
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);
        await TodaysApprovalsClosedAsync();
        await PrepareStatisticsAsync(PublicTables.ClearancesByCategory, PublicOutputs.Month, start, closeTodaysBlotter: false);

        // A draft of the month before, reported as its arrestee's by a citation issued in the period.
        var draft = await IncidentAsync("26-963002", null, occurred.AddMonths(-1), ("23H", Plain()));
        await IssuedCitationAsync(await CreateNameAsync("CITED", "LATER", new DateTime(1980, 1, 1)), "CT-963002", draft, occurred);
        Assert.Contains("counts as cleared in this one has not left draft", (await PeriodOpenAsync(PublicTables.ClearancesByCategory, start)).Message);
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, start, closeTodaysBlotter: false);
    }

    [Fact]
    public async Task An_arrest_charge_whose_category_can_reveal_family_violence_or_a_child_prints_the_agencys_neutral_label()
    {
        // Arrests of adults linked to no incident: nothing on the records but the charge's catalog name says that a family
        // member or a child was involved, so no other rule reduces their rows.
        // Each made at a street address: a property or society charge prints it, a labelled one never does.
        var elm = await LocationAsync("1204", "Elm", "78704");
        async Task<Guid> ArrestFor(string number, Guid charge) =>
            await ArrestAsync(await CreateNameAsync("ARRESTEE" + number, "ADULT", new DateTime(1980, 1, 1)), number, elm, [charge]);
        var familyAssault = await ArrestFor("AR-L1",
            await ChargeAsync("13990031", "ASSAULT CAUSES BODILY INJURY FAMILY MEMBER", ["13A", "13B"], OffenseLevel.ClassAMisdemeanor));
        var childInjury = await ArrestFor("AR-L2",
            await ChargeAsync("13990043", "INJ CHILD/ELDERLY/DISABLED W/INT BODILY INJ", ["13A", "13B"], OffenseLevel.ThirdDegreeFelony));
        var endangerment = await ArrestFor("AR-L3",
            await ChargeAsync("38990040", "ABANDON/ENDANGER CHILD INDV W/O INTENT RETURN", ["90F", "90Z"], OffenseLevel.ThirdDegreeFelony));
        var pornography = await ArrestFor("AR-L4",
            await ChargeAsync("37040027", "POSS OF CHILD PORNOGRAPHY <10 VISUAL DEPIC", "370", OffenseLevel.SecondDegreeFelony));
        var unmapped = await ArrestFor("AR-L5", await ChargeAsync("99990001", "CURFEW VIOLATION BY A MINOR", [], OffenseLevel.ClassCMisdemeanor));
        var vehicleBurglary = await ArrestFor("AR-L6", await ChargeAsync("22990005", "BURGLARY OF VEHICLE", "23F", OffenseLevel.ClassAMisdemeanor));
        var dwi = await ArrestFor("AR-L7", await ChargeAsync("54040009", "DRIVING WHILE INTOXICATED", "90D", OffenseLevel.ClassBMisdemeanor));
        // A charge in "all other offenses" (90Z) whose arrest's NIBRS arrest offense (DE 45) is an assault: the arrest's own
        // offense puts it in a labelled category.
        var protectiveOrder = await ArrestFor("AR-L8",
            await ChargeAsync("13990039", "MODIFICATION OF ORDER ON CONV FOR FAMILY VIOL", "90Z", OffenseLevel.ClassBMisdemeanor));
        await Send(new AcquireArrestLockCommand(protectiveOrder));
        await Send(new UpdateArrestNibrsCommand(protectiveOrder, new NibrsArresteeDetails { ArrestOffenseCode = "13B" }));
        // A charge with no NIBRS code stays unknown whatever DE 45 says: DE 45 only adds a labelled category.
        var familyOffense = await ArrestFor("AR-L9", await ChargeAsync("38999999", "FAMILY OFFENSES CLASS C", [], OffenseLevel.ClassCMisdemeanor));
        await Send(new AcquireArrestLockCommand(familyOffense));
        await Send(new UpdateArrestNibrsCommand(familyOffense, new NibrsArresteeDetails { ArrestOffenseCode = "90Z" }));
        var robbery = await ArrestFor("AR-L10", await ChargeAsync("29990001", "ROBBERY", "120", OffenseLevel.SecondDegreeFelony));
        var today = PublicOutputRulesToday();
        // Pornography is sensitive by default since the owner's ruling of 6 December, which reduces its row: taken out here so
        // the label's own rule is seen (A_pornography_row_prints_no_place_by_default has the default).
        await SetAsync(ConfigurationKeys.PublicSensitiveOffensesExtra, ReportSettingValues.None);

        var blotter = await PrepareBlotterAsync(today);

        Assert.All(blotter.Rows, r => Assert.Equal(BlotterTreatment.Full, r.Treatment));
        Assert.Equal($"Charge not described, {OffenseLevel.ClassAMisdemeanor.Label()}", Row(blotter, familyAssault).Printed.What);
        Assert.Equal($"Charge not described, {OffenseLevel.ThirdDegreeFelony.Label()}", Row(blotter, childInjury).Printed.What);
        Assert.Equal($"Charge not described, {OffenseLevel.ThirdDegreeFelony.Label()}", Row(blotter, endangerment).Printed.What);
        Assert.Equal($"Charge not described, {OffenseLevel.SecondDegreeFelony.Label()}", Row(blotter, pornography).Printed.What);
        // A charge with no NIBRS code: its category is not known, so it fails closed.
        Assert.Equal($"Charge not described, {OffenseLevel.ClassCMisdemeanor.Label()}", Row(blotter, unmapped).Printed.What);
        // Other categories print the NIBRS offense name (the owner's ruling of 6 December), never the catalog description.
        Assert.Equal($"Theft From Motor Vehicle, {OffenseLevel.ClassAMisdemeanor.Label()}", Row(blotter, vehicleBurglary).Printed.What);
        Assert.Equal($"Driving Under the Influence, {OffenseLevel.ClassBMisdemeanor.Label()}", Row(blotter, dwi).Printed.What);
        Assert.Equal($"Charge not described, {OffenseLevel.ClassBMisdemeanor.Label()}", Row(blotter, protectiveOrder).Printed.What);
        Assert.Equal($"Charge not described, {OffenseLevel.ClassCMisdemeanor.Label()}", Row(blotter, familyOffense).Printed.What);
        Assert.Equal($"Charge not described, {OffenseLevel.SecondDegreeFelony.Label()}", Row(blotter, robbery).Printed.What);
        // A labelled row prints no place, though pornography is a crime against society and a robbery one against property:
        // otherwise their place would tell them from the labelled crimes against a person. Other charges print theirs.
        foreach (var labelled in new[] { familyAssault, childInjury, endangerment, pornography, unmapped, protectiveOrder, familyOffense, robbery })
            Assert.Null(Row(blotter, labelled).Printed.Where);
        Assert.Equal("1200 block of Elm", Row(blotter, vehicleBurglary).Printed.Where);
        Assert.Equal("1200 block of Elm", Row(blotter, dwi).Printed.Where);
        var printed = PrintedText(blotter);
        foreach (var never in new[] { "FAMILY", "CHILD", "PORNOGRAPHY", "MINOR", "BURGLARY OF VEHICLE", "INTOXICATED" })
            Assert.DoesNotContain(never, printed);
        Assert.Contains(blotter.Notes, n => n.Contains("\"Charge not described\", with its level", StringComparison.Ordinal));
        Assert.Contains(blotter.Notes, n => n.Contains("an arrest's charge, are named as the FBI names them", StringComparison.Ordinal));

        // The label is the agency's own words.
        await SetAsync(ConfigurationKeys.BlotterNeutralChargeLabel, " Charge withheld ");
        var relabelled = await PrepareBlotterAsync(today);
        Assert.Equal($"Charge withheld, {OffenseLevel.ClassAMisdemeanor.Label()}", Row(relabelled, familyAssault).Printed.What);
        Assert.Contains(relabelled.Notes, n => n.Contains("\"Charge withheld\", with its level", StringComparison.Ordinal));
        Assert.NotEqual(blotter.Fingerprint, relabelled.Fingerprint);

        // The agency may choose the catalog's description instead: the labelled categories keep the label all the same.
        await SetAsync(ConfigurationKeys.BlotterChargeWording, ReportSettingValues.CatalogDescription);
        var described = await PrepareBlotterAsync(today);
        Assert.Equal($"BURGLARY OF VEHICLE, {OffenseLevel.ClassAMisdemeanor.Label()}", Row(described, vehicleBurglary).Printed.What);
        Assert.Equal($"DRIVING WHILE INTOXICATED, {OffenseLevel.ClassBMisdemeanor.Label()}", Row(described, dwi).Printed.What);
        Assert.Equal($"Charge withheld, {OffenseLevel.ClassAMisdemeanor.Label()}", Row(described, familyAssault).Printed.What);
        Assert.DoesNotContain(described.Notes, n => n.Contains("an arrest's charge, are named as the FBI names them", StringComparison.Ordinal));
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 2): a charge is named by its NIBRS offense. One the catalog maps to several
    /// offenses is named by the arrest's own NIBRS arrest offense (DE 45) when it is one of them; with none settled, it prints
    /// the neutral label (failing closed: the description is what the ruling replaces), and no place.
    /// </summary>
    [Fact]
    public async Task A_charge_mapped_to_several_offenses_is_named_by_the_arrests_offense_or_else_labelled()
    {
        var elm = await LocationAsync("1204", "Elm", "78704");
        var theft = await ChargeAsync("23990777", "THEFT PROP FROM GROCERY STORE >=$100<$750", ["23C", "23H"], OffenseLevel.ClassBMisdemeanor);
        async Task<Guid> ArrestFor(string number) =>
            await ArrestAsync(await CreateNameAsync("SHOPPER" + number, "ADULT", new DateTime(1980, 1, 1)), number, elm, [theft]);
        var unsettled = await ArrestFor("AR-S1");
        var settled = await ArrestFor("AR-S2");
        await Send(new AcquireArrestLockCommand(settled));
        await Send(new UpdateArrestNibrsCommand(settled, new NibrsArresteeDetails { ArrestOffenseCode = "23C" }));

        var blotter = await PrepareBlotterAsync(PublicOutputRulesToday());

        Assert.Equal($"Charge not described, {OffenseLevel.ClassBMisdemeanor.Label()}", Row(blotter, unsettled).Printed.What);
        Assert.Null(Row(blotter, unsettled).Printed.Where);
        Assert.Equal($"Shoplifting, {OffenseLevel.ClassBMisdemeanor.Label()}", Row(blotter, settled).Printed.What);
        Assert.Equal("1200 block of Elm", Row(blotter, settled).Printed.Where);
        Assert.DoesNotContain("GROCERY", PrintedText(blotter));
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 2): pornography (370) joins the sensitive list by default, so its incident and
    /// arrest rows are reduced and print no place, number or offense; an agency may take it out.
    /// </summary>
    [Fact]
    public async Task A_pornography_row_prints_no_place_by_default()
    {
        var elm = await LocationAsync("1204", "Elm", "78704");
        var incident = await IncidentAsync("26-370001", elm, ("370", Plain()));
        await OpenAsync(incident);
        var arrest = await ArrestAsync(await CreateNameAsync("OBSCENE", "ADULT", new DateTime(1980, 1, 1)), "AR-P1", elm,
            [await ChargeAsync("37990001", "OBSCENITY", "370", OffenseLevel.ClassAMisdemeanor)]);
        var date = await ApprovedDateAsync(incident);

        var blotter = await PrepareBlotterAsync(date);

        foreach (var row in new[] { Row(blotter, incident), Row(blotter, arrest) })
        {
            Assert.Equal(BlotterTreatment.Reduced, row.Treatment);
            Assert.Null(row.Printed.Where);
            Assert.Null(row.Printed.Number);
            Assert.Equal("Crime against society", row.Printed.What);
        }

        await SetAsync(ConfigurationKeys.PublicSensitiveOffensesExtra, ReportSettingValues.None);
        var unreduced = await PrepareBlotterAsync(date);
        Assert.Equal(BlotterTreatment.Full, Row(unreduced, incident).Treatment);
        Assert.Equal("1200 block of Elm", Row(unreduced, incident).Printed.Where);
    }

    // ---------------------------------------------------------------------------------------------
    // The hundred block stays current (spec Review, PR 3, item 12)
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, "1200 block of N Main", "1200 block of North Main")]
    [InlineData(true, "Main & N Fifth", "Main & North Fifth")]
    public async Task Relabelling_a_street_direction_queues_the_locations_that_use_it(bool onCrossStreet, string before, string after)
    {
        var north = await RoleAsync(PicklistTypes.Direction, "N");
        Guid locationId;
        await using (var db = CreateDb())
        {
            var location = new LocationFactory().Create(JurisdictionId, onCrossStreet
                ? new LocationContent
                {
                    Kind = LocationKinds.Intersection, StreetAddress = "Main", CrossPreDirectionId = north, CrossStreetName = "Fifth", City = "Austin", Zip = "78701",
                }
                : new LocationContent { StreetNumber = "1234", PreDirectionId = north, StreetAddress = "Main", City = "Austin", Zip = "78701" });
            db.Locations.Add(location);
            await db.SaveChangesAsync();
            locationId = location.Id;
        }
        var incident = await IncidentAsync("26-950001", locationId, ("220", Plain()));
        await OpenAsync(incident);
        await using (var db = CreateDb())
        {
            await db.ReportFactsQueue.IgnoreQueryFilters().ExecuteDeleteAsync();
            Assert.Equal(before, await db.IncidentFacts.Where(f => f.IncidentId == incident).Select(f => f.HundredBlock).SingleAsync());
            var item = await db.PicklistItems.SingleAsync(p => p.Id == north);
            item.UpdateLabel("North");
            await db.SaveChangesAsync();
        }

        await using (var db = CreateDb())
            Assert.Contains(await db.ReportFactsQueue.IgnoreQueryFilters().ToListAsync(),
                q => q.RecordType == ReportFactRecordTypes.Location && q.RecordId == locationId);
        await RunFactsWorkerAsync();
        await using (var db = CreateDb())
            Assert.Equal(after, await db.IncidentFacts.Where(f => f.IncidentId == incident).Select(f => f.HundredBlock).SingleAsync());
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    private static DateOnly PublicOutputRulesToday() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone));

    /// <summary>The first day of last month, and a wall-clock time in it.</summary>
    private static (DateOnly Start, DateTime Occurred) LastMonth()
    {
        var today = PublicOutputRulesToday();
        var start = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        return (start, start.ToDateTime(new TimeOnly(14, 0)).AddDays(9));
    }

    private static IncidentOffenseDetails Plain(string attempted = "C", string bias = "88", string weapon = "") => new()
    {
        AttemptedCompleted = attempted,
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = [bias],
        LocationType = "20",
        Weapons = weapon.Length == 0 ? [] : [new NibrsWeapon(weapon)],
    };

    private async Task<Guid> LocationAsync(string number, string street, string zip)
    {
        var location = new LocationFactory().Create(JurisdictionId, street, "Austin", streetNumber: number, zip: zip);
        await using var db = CreateDb();
        await LocationMatchKeyBuilder.SetAsync(db, location, default);
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    }

    /// <summary>An incident in Draft, occurred yesterday at 22:15 in the agency's zone, with its offenses.</summary>
    private Task<Guid> IncidentAsync(string number, Guid? location, params (string Code, IncidentOffenseDetails Details)[] offenses) =>
        IncidentAsync(number, location, PublicOutputRulesToday().AddDays(-1).ToDateTime(new TimeOnly(22, 15)), offenses);

    private async Task<Guid> IncidentAsync(string number, Guid? location, DateTime occurredLocal, params (string Code, IncidentOffenseDetails Details)[] offenses)
    {
        var id = await CreateIncidentAsync(open: false, number: number);
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == id);
            var context = new UserModificationContext(UserA);
            if (location is { } l)
                incident.SetLocation(l, context);
            incident.UpdateDetails(incident.Details, TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(occurredLocal, DateTimeKind.Unspecified), Zone), context, Zone);
            await db.SaveChangesAsync();
        }
        foreach (var (code, details) in offenses)
            await Send(new SaveIncidentOffenseCommand(id, null, code, details));
        return id;
    }

    private async Task<(Guid Incident, Guid Victim)> VictimAsync(string number, DateTime occurred, string sex, string age = "30", string race = "W")
    {
        var incident = await IncidentAsync(number, null, occurred, ("13B", Plain(weapon: "40")));
        var victim = await Send(new SaveIncidentVictimCommand(incident, null, new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["13B"], Age = age, Sex = sex, Race = race }));
        await OpenAsync(incident);
        return (incident, victim);
    }

    private async Task LinkAsync(Guid incidentId, Guid nameId, string role) =>
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, role)));

    private async Task OpenAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        incident.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        await db.SaveChangesAsync();
    }

    private Task<Guid> ChargeAsync(string dps, string name, string nibrs, OffenseLevel level) => ChargeAsync(dps, name, [nibrs], level);

    /// <summary>A DPS charge mapped as the Texas table maps it: to one NIBRS code, several ("11A, 11B, 11C"), or none (the agency decides).</summary>
    private async Task<Guid> ChargeAsync(string dps, string name, IReadOnlyList<string> nibrs, OffenseLevel level)
    {
        var charge = Charge.FromDpsList(JurisdictionId, AgencyA, dps, name, level.ToDpsCode(), "00.00", level, 1, new DateOnly(2019, 9, 1));
        charge.ApplyNibrsMapping(nibrs.Count == 0 ? NibrsMappingKind.LocalAgencyDecision : NibrsMappingKind.Reportable, nibrs, string.Join(", ", nibrs));
        await using var db = CreateDb();
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    /// <summary>An opened arrest made today (or at <paramref name="arrestedAt"/>), with its charges, location and incidents.</summary>
    private async Task<Guid> ArrestAsync(Guid person, string number, Guid? location, IReadOnlyList<Guid> charges, Guid? incident = null, DateTime? arrestedAt = null)
    {
        var numbers = new List<long>();
        if (incident is { } linked)
        {
            await using var read = CreateDb();
            numbers.Add(await read.Incidents.Where(i => i.Id == linked).Select(i => i.RecordNumber).SingleAsync());
        }
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone);
        var at = arrestedAt ?? local.Date.AddHours(local.Hour);
        var recordNumber = await Send(new CreateArrestCommand(person, at, numbers, number));
        await using var db = CreateDb();
        var arrest = await db.Arrests.SingleAsync(a => a.RecordNumber == recordNumber);
        foreach (var charge in charges)
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, arrest.Id, charge, UserA));
        if (location is { } l)
            db.Entry(arrest).Property(a => a.LocationId).CurrentValue = l;
        await db.SaveChangesAsync();
        arrest.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private async Task RestrictAsync(Guid recordId, string type, RecordRestrictions restrictions)
    {
        await using var db = CreateDb();
        var existing = await db.Set<RestrictedRecord>().FirstOrDefaultAsync(r => r.RecordId == recordId);
        if (existing is null)
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(recordId, JurisdictionId, AgencyA, type, restrictions, DateTime.UtcNow));
        else
            existing.Set(existing.Flags | restrictions, DateTime.UtcNow);
        await db.SaveChangesAsync();
    }

    /// <summary>Sets an agency setting as someone who holds admin.config and reports.public, as the public output rules need.</summary>
    private async Task SetAsync(string key, string value)
    {
        var (user, agency, permissions) = Acting;
        ActWith(RolePermissions.For(RoleNames.Admin).Append(Permissions.ReportsPublic).ToHashSet(StringComparer.Ordinal));
        await Send(new SetAgencyConfigurationCommand(key, value));
        ActAs(user, agency);
        ActWith(permissions);
    }

    private async Task<DateOnly> ApprovedDateAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.IncidentFacts.Where(f => f.IncidentId == incidentId).Select(f => f.ApprovedDate).SingleAsync();
    }

    /// <summary>Every record's facts are built and nothing is queued: what a public output needs (D34).</summary>
    private async Task FactsReadyAsync()
    {
        await using var db = CreateDb();
        await db.ReportFactsQueue.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.ReportFactsStates.IgnoreQueryFilters().ExecuteDeleteAsync();
        var state = new ReportFactsState(JurisdictionId, AgencyA, DateTime.UtcNow, ReportFactBuilder.Version);
        state.CompleteFirstFill(DateTime.UtcNow);
        db.ReportFactsStates.Add(state);
        await db.SaveChangesAsync();
    }

    /// <summary>One pass of the facts worker, as the host runs it, then the facts marked ready.</summary>
    private async Task RunFactsWorkerAsync()
    {
        var (user, agency, permissions) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            await ReportFactsWork.RunAsync(db, JurisdictionId, DateTime.UtcNow, false, default);
        }
        finally
        {
            ActAs(user, agency);
            ActWith(permissions);
        }
    }

    /// <summary>The blotter prepared by a Command user (UserA, who authored the records).</summary>
    private async Task<PreparedBlotterDto> PrepareBlotterAsync(
        DateOnly date, IReadOnlyList<string>? confirmed = null, IReadOnlyList<string>? leftOut = null, IReadOnlySet<string>? permissions = null)
    {
        await FactsReadyAsync();
        ActAs(UserA, AgencyA);
        ActInRole(RoleNames.Command, permissions);
        try
        {
            return await Send(new PrepareMediaBlotterCommand(date, confirmed, leftOut));
        }
        finally
        {
            ActWith(null);
        }
    }

    /// <summary>
    /// A table prepared by a Command user (UserA). The reports these tests approve today are on today's blotter, so unless the
    /// test is about that, a day passes for them first: a table waits until its period's blotters have all closed (the owner's
    /// ruling of 4 December).
    /// </summary>
    private async Task<PreparedStatisticsDto> PrepareStatisticsAsync(string table, string period, DateOnly start, bool closeTodaysBlotter = true)
    {
        if (closeTodaysBlotter)
            await TodaysApprovalsClosedAsync();
        await FactsReadyAsync();
        ActAs(UserA, AgencyA);
        ActInRole(RoleNames.Command);
        try
        {
            return await Send(new PreparePublicStatisticsCommand(table, period, start));
        }
        finally
        {
            ActWith(null);
        }
    }

    /// <summary>The tables as the page that prepares one is given them.</summary>
    private async Task<IReadOnlyList<PublicTableDefinition>> TablesOfferedAsync()
    {
        ActInRole(RoleNames.Command);
        try
        {
            return await Send(new GetPublicTablesQuery());
        }
        finally
        {
            ActWith(null);
        }
    }

    /// <summary>A citation issued at <paramref name="issuedAt"/> (agency wall clock), linked to an incident as its arrestee's report.</summary>
    private async Task IssuedCitationAsync(Guid person, string number, Guid incidentId, DateTime issuedAt)
    {
        await using var db = CreateDb();
        var citation = new Citation(JurisdictionId, AgencyA, "Citation", issuedAt, number, Zone);
        var context = new UserModificationContext(UserA);
        citation.UpdateDetails("Citation", issuedAt, Guid.NewGuid(), number, person, context, Zone);
        citation.AcquireLock(context, TimeSpan.FromMinutes(15));
        citation.Issue(context, new CitationIssueFacts(
            HasDefendantName: true, HasDefendantAddress: true, HasOffense: true, HasOffenseLocation: true,
            HasOfficerName: true, HasCourtAddress: true,
            CourtAppearanceDateTime: issuedAt.Date.AddDays(30).AddHours(9),
            HasViolationStatute: true, HasOfficerIdentifier: true, HasOfficerUnit: true,
            HasDefendantDateOfBirth: true, HasDriversLicense: true, HasVehiclePlate: true,
            HasDefendantSignature: true), CitationIssuePolicy.Default);
        citation.ReleaseLock(context);
        db.Citations.Add(citation);
        db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incidentId, citation.Id, UserA));
        await db.SaveChangesAsync();
    }

    /// <summary>Writes an incident's columns directly, as a later edit, an older record or a deletion would have left them.</summary>
    private async Task StampAsync(Guid incidentId, Action<UpdateSettersBuilder<Incident>> set)
    {
        await using var db = CreateDb();
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).ExecuteUpdateAsync(set);
    }

    /// <summary>A month's table refused while its period is still being blottered (the owner's ruling of 4 December).</summary>
    private async Task<DomainException> PeriodOpenAsync(string table, DateOnly start, IReadOnlySet<string>? permissions = null)
    {
        await FactsReadyAsync();
        ActAs(UserA, AgencyA);
        ActInRole(RoleNames.Command, permissions);
        try
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new PreparePublicStatisticsCommand(table, PublicOutputs.Month, start)));
            Assert.Equal(PublicOutputCodes.PeriodOpen, refused.Code);
            return refused;
        }
        finally
        {
            ActWith(null);
        }
    }

    /// <summary>
    /// A day passes for every report of the agency approved today: each first left Draft a day earlier, so the blotter it is
    /// on has closed. Its facts are built again, as the projector would have built them then.
    /// </summary>
    private async Task TodaysApprovalsClosedAsync()
    {
        var startOfToday = TimeZoneInfo.ConvertTimeToUtc(PublicOutputRulesToday().ToDateTime(TimeOnly.MinValue), Zone);
        List<Guid> moved;
        await using (var db = CreateDb())
        {
            var incidents = await db.Incidents.IgnoreQueryFilters()
                .Where(i => i.AgencyId == AgencyA && i.FirstOpenedAtUtc != null && i.FirstOpenedAtUtc >= startOfToday)
                .ToListAsync();
            foreach (var incident in incidents)
                db.Entry(incident).Property(i => i.FirstOpenedAtUtc).CurrentValue = incident.FirstOpenedAtUtc!.Value.AddDays(-1);
            await db.SaveChangesAsync();
            moved = incidents.Select(i => i.Id).ToList();
        }
        foreach (var id in moved)
        {
            await using var db = CreateDb();
            await ReportFactBuilder.BuildIncidentAsync(db, id, default);
        }
    }

    private static BlotterRowContent Row(PreparedBlotterDto blotter, Guid recordId) => blotter.Rows.Single(r => r.RecordId == recordId);

    private static PublicTableCellDto Cell(PublicTableDto table, string row) => table.Rows.Single(r => r.Key == row).Cells.Single();

    private static string PrintedText(PreparedBlotterDto blotter) =>
        string.Join("\n", blotter.Rows.Where(r => r.Prints).Select(r => string.Join(" | ", r.Printed.Number, r.Printed.When, r.Printed.What, r.Printed.Where,
            r.Printed.Status, r.Printed.LinkedIncident)));
}
