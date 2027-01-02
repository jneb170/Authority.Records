using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// The owner's ruling of 24 December 2026 (roadmap 1.12): a place called after a protected victim keeps its name in the packet of that victim's own case. In any
/// other case the packet gives its street and city, and says that a name is withheld, but neither whose nor why.
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    private const string PlaceNameWithheld = "Place name withheld. Ask the records office.";

    [Fact]
    public async Task The_filing_packet_names_a_place_after_the_cases_own_victim_and_after_no_other()
    {
        var s = await FilingSetupAsync();
        // The defendant lives in the home of Alma Quellinger, where the report and the arrest happened too.
        var victim = await VictimAsync(s, new LocationContent
        {
            Kind = LocationKinds.Address, StreetNumber = "4512", StreetAddress = "Harborview", City = "Plano", Zip = "75074", AptSuite = "B",
            PlaceNames = ["Quellinger residence", "The blue house"],
        });
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        async Task<string?[]> PlacesAsync()
        {
            var packet = await Send(new ExportFilingPacketCommand(filingId, null));
            return [packet.Defendant.Address, packet.Arrest!.Location, packet.Offense.Location];
        }

        // Nobody is protected.
        const string named = "Quellinger residence, 4512 Harborview #B, Plano 75074";
        Assert.All(await PlacesAsync(), place => Assert.Equal(named, place));

        // Protected on another report than the one the case is on.
        await ProtectAsync(victim, (await CreateOpenIncidentAsync()).Id);
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        Assert.All(await PlacesAsync(), place => Assert.Equal($"4512 Harborview #B, Plano 75074 ({PlaceNameWithheld})", place));

        // And on this one: its prosecutor is told.
        await ProtectAsync(victim, s.Incident.Id);
        Assert.All(await PlacesAsync(), place => Assert.Equal(named, place));
    }

    /// <summary>Entered twice, protected by the first record on another report and by the second on the case's own, and merged since: one victim, and the case is hers.</summary>
    [Fact]
    public async Task The_filing_packet_knows_the_cases_own_victim_by_a_record_merged_with_the_one_on_it()
    {
        var s = await FilingSetupAsync();
        var home = new LocationContent
        {
            Kind = LocationKinds.Address, StreetNumber = "4512", StreetAddress = "Harborview", City = "Plano", Zip = "75074", PlaceNames = ["Quellinger residence"],
        };
        var (first, second) = (await VictimAsync(s, home), await VictimAsync(s, home));
        await ProtectAsync(first, (await CreateOpenIncidentAsync()).Id);
        await ProtectAsync(second, s.Incident.Id);
        await using (var db = CreateDb())
        {
            await db.Names.Where(n => n.Id == first).ExecuteUpdateAsync(x => x.SetProperty(n => n.MergedIntoNameId, second));
            // Both at the home where the defendant lives.
            var at = await db.Names.Where(n => n.Id == second).Select(n => n.PrimaryLocationId).SingleAsync();
            await db.Names.Where(n => n.Id == first).ExecuteUpdateAsync(x => x.SetProperty(n => n.PrimaryLocationId, at));
        }
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);

        var packet = await Send(new ExportFilingPacketCommand(await StartFilingAsync(s), null));

        Assert.Equal("Quellinger residence, 4512 Harborview, Plano 75074", packet.Defendant.Address);
    }

    /// <summary>The place is called after a name that the victim had, and no longer has (roadmap 1.29, D17).</summary>
    [Fact]
    public async Task The_filing_packet_withholds_a_place_called_after_a_name_that_the_victim_had()
    {
        var s = await FilingSetupAsync();
        var victim = await VictimAsync(s, new LocationContent
        {
            Kind = LocationKinds.Address, StreetNumber = "4512", StreetAddress = "Harborview", City = "Plano", Zip = "75074", PlaceNames = ["Formerlast residence"],
        });
        foreach (var surname in new[] { "FORMERLAST", "QUELLINGER" })
            await using (var db = CreateDb())
            {
                db.Entry(await db.Names.SingleAsync(n => n.Id == victim)).Property(n => n.LastOrBusinessName).CurrentValue = surname;
                await db.SaveChangesAsync();
            }
        await ProtectAsync(victim, (await CreateOpenIncidentAsync()).Id);
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);

        var packet = await Send(new ExportFilingPacketCommand(filingId, null));

        Assert.Equal($"4512 Harborview, Plano 75074 ({PlaceNameWithheld})", packet.Defendant.Address);
        Assert.DoesNotContain("Formerlast", packet.Serialize(), StringComparison.OrdinalIgnoreCase);

        // In her own case its prosecutor is told.
        await ProtectAsync(victim, s.Incident.Id);
        Assert.Equal("Formerlast residence, 4512 Harborview, Plano 75074", (await Send(new ExportFilingPacketCommand(filingId, null))).Defendant.Address);
    }

    /// <summary>What the packet says of a place whose name is withheld, by what is recorded of it.</summary>
    [Theory]
    // The address from the map, with its state, as any other place's.
    [InlineData("4512", "Harborview Ln", "Plano", "Quellinger residence, 4512 Harborview Ln, Plano, TX 75074", false, "4512 Harborview Ln, Plano, TX 75074")]
    // What was typed into it is left out with the name.
    [InlineData("4512", "Harborview Ln", "Plano", "4512 Harborview Ln, behind the Quellinger barn, Plano", false, "4512 Harborview Ln, Plano")]
    // No street: the city alone.
    [InlineData(null, null, "Plano", null, false, "Plano")]
    // Neither: its point.
    [InlineData(null, null, null, null, true, "33.0198,-96.6989")]
    // One that is known by its point alone keeps it beside the city.
    [InlineData(null, null, "Plano", null, true, "33.0198,-96.6989, Plano", LocationKinds.CoordinatesOnly)]
    public async Task A_place_whose_name_the_filing_packet_withholds_is_its_street_and_city(
        string? number, string? street, string? city, string? address, bool hasPoint, string expected, string? kind = null)
    {
        var s = await FilingSetupAsync();
        var victim = await VictimAsync(s, new LocationContent
        {
            Kind = kind ?? (street is null ? LocationKinds.NamedPlace : LocationKinds.Address), StreetNumber = number, StreetAddress = street, City = city, Address = address,
            Latitude = hasPoint ? 33.0198 : null, Longitude = hasPoint ? -96.6989 : null, PlaceNames = ["Quellinger farm"],
        });
        await ProtectAsync(victim, (await CreateOpenIncidentAsync()).Id);
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);

        var packet = await Send(new ExportFilingPacketCommand(await StartFilingAsync(s), null));

        Assert.Equal($"{expected} ({PlaceNameWithheld})", packet.Defendant.Address);
        Assert.DoesNotContain("Quellinger", packet.Serialize(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A victim who lives with the defendant, at the place of the report and of the arrest.</summary>
    private async Task<Guid> VictimAsync(FilingSetup s, LocationContent content)
    {
        await using var db = CreateDb();
        var home = new LocationFactory().Create(JurisdictionId, content);
        var victim = new Name(JurisdictionId, AgencyA, NameTypes.Person, "QUELLINGER", "ALMA", null, null, null, new DateTime(1985, 6, 1), null, null, null, null, null,
            null, null, null, null, null, null, true, null);
        db.AddRange(home, victim);
        await db.SaveChangesAsync();
        victim.SetLocations(home.Id, null, new UserModificationContext(Sergeant));
        (await db.Names.SingleAsync(n => n.Id == s.DefendantId)).SetLocations(home.Id, null, new UserModificationContext(Sergeant));
        await db.SaveChangesAsync();
        await db.Incidents.Where(i => i.Id == s.Incident.Id).ExecuteUpdateAsync(x => x.SetProperty(i => i.LocationId, home.Id));
        await db.Arrests.Where(a => a.Id == s.ArrestId).ExecuteUpdateAsync(x => x.SetProperty(a => a.LocationId, home.Id));
        return victim.Id;
    }

    private async Task ProtectAsync(Guid victim, Guid incident)
    {
        await using var db = CreateDb();
        var role = await db.PicklistItems.Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == "Victim").Select(p => p.Id).SingleAsync();
        var involvement = new NameInvolvement(JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, incident, victim, role, null, 1, ReportingOfficer);
        db.AddRange(involvement, VictimPseudonym.Record(JurisdictionId, AgencyA, involvement.Id, InvolvementOwnerTypes.Incident, incident, victim,
            "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20), new DateOnly(2026, 12, 1), VictimPseudonyms.Texas, ["QUELLINGER", "ALMA"], Sergeant,
            new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)));
        await db.SaveChangesAsync();
    }
}
