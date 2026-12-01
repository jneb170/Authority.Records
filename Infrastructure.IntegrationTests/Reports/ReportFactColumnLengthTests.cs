using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// A fact column that copies a column of a record is at least as long as that column (roadmap 1.21 PR 3). SQLite ignores
/// lengths, so only PostgreSQL would refuse the write, and the facts of that record would never be built: the charge
/// catalog's crime-against value "Person, Property, Society" did exactly that before the columns were widened.
/// </summary>
public sealed class ReportFactColumnLengthTests
{
    private static readonly (Type Fact, string Column, Type Source, string SourceColumn)[] Copies =
    [
        .. Places(typeof(IncidentFact)), .. Places(typeof(OffenseFact)), .. Places(typeof(VictimFact)),
        .. Places(typeof(ArrestFact)), .. Places(typeof(ArrestChargeFact)),
        .. Places(typeof(CitationFact)), .. Places(typeof(ViolationFact)),
        (typeof(IncidentFact), nameof(IncidentFact.ReviewStatus), typeof(Incident), nameof(Incident.ReviewStatus)),
        (typeof(IncidentFact), nameof(IncidentFact.ExceptionalClearance), typeof(Incident), nameof(Incident.ExceptionalClearance)),
        (typeof(OffenseFact), nameof(OffenseFact.OffenseCode), typeof(IncidentOffense), nameof(IncidentOffense.OffenseCode)),
        (typeof(OffenseFact), nameof(OffenseFact.LocationType), typeof(IncidentOffense), nameof(IncidentOffense.LocationType)),
        (typeof(OffenseFact), nameof(OffenseFact.MethodOfEntry), typeof(IncidentOffense), nameof(IncidentOffense.MethodOfEntry)),
        (typeof(VictimFact), nameof(VictimFact.VictimType), typeof(IncidentVictim), nameof(IncidentVictim.VictimType)),
        (typeof(VictimFact), nameof(VictimFact.Sex), typeof(IncidentVictim), nameof(IncidentVictim.Sex)),
        (typeof(VictimFact), nameof(VictimFact.Race), typeof(IncidentVictim), nameof(IncidentVictim.Race)),
        (typeof(VictimFact), nameof(VictimFact.Ethnicity), typeof(IncidentVictim), nameof(IncidentVictim.Ethnicity)),
        (typeof(VictimFact), nameof(VictimFact.ResidentStatus), typeof(IncidentVictim), nameof(IncidentVictim.ResidentStatus)),
        .. Arrestee(typeof(ArrestFact)), .. Arrestee(typeof(ArrestChargeFact)),
        .. Charged(typeof(ArrestChargeFact)), .. Charged(typeof(ViolationFact)),
        (typeof(CitationFact), nameof(CitationFact.Sex), typeof(Citation), nameof(Citation.NibrsSex)),
        (typeof(CitationFact), nameof(CitationFact.Race), typeof(Citation), nameof(Citation.NibrsRace)),
        (typeof(CitationFact), nameof(CitationFact.Ethnicity), typeof(Citation), nameof(Citation.NibrsEthnicity)),
        (typeof(CaseFact), nameof(CaseFact.Disposition), typeof(Case), nameof(Case.Disposition)),
        (typeof(CaseFact), nameof(CaseFact.ScreeningDecision), typeof(Case), nameof(Case.ScreeningDecision)),
        (typeof(CaseFact), nameof(CaseFact.LatestFilingStatus), typeof(CaseReadModel), nameof(CaseReadModel.LatestFilingStatus)),
    ];

    private static IEnumerable<(Type, string, Type, string)> Places(Type fact) =>
    [
        (fact, "AreaZip", typeof(Location), nameof(Location.Zip)),
        (fact, "AreaCity", typeof(Location), nameof(Location.City)),
    ];

    private static IEnumerable<(Type, string, Type, string)> Arrestee(Type fact) =>
    [
        (fact, nameof(ArrestFact.ArrestType), typeof(Arrest), nameof(Arrest.NibrsTypeOfArrest)),
        (fact, nameof(ArrestFact.NibrsArrestOffenseCode), typeof(Arrest), nameof(Arrest.NibrsArrestOffenseCode)),
        (fact, nameof(ArrestFact.Sex), typeof(Arrest), nameof(Arrest.NibrsSex)),
        (fact, nameof(ArrestFact.Race), typeof(Arrest), nameof(Arrest.NibrsRace)),
        (fact, nameof(ArrestFact.Ethnicity), typeof(Arrest), nameof(Arrest.NibrsEthnicity)),
        (fact, nameof(ArrestFact.MostSeriousLevel), typeof(Charge), nameof(Charge.ChargeLevel)),
        (fact, nameof(ArrestFact.MostSeriousNibrsCode), typeof(Charge), nameof(Charge.UcrCode)),
    ];

    private static IEnumerable<(Type, string, Type, string)> Charged(Type fact) =>
    [
        (fact, nameof(ArrestChargeFact.Level), typeof(Charge), nameof(Charge.ChargeLevel)),
        (fact, nameof(ArrestChargeFact.NibrsCode), typeof(Charge), nameof(Charge.UcrCode)),
        (fact, nameof(ArrestChargeFact.CrimeAgainst), typeof(Charge), nameof(Charge.CrimeAgainst)),
        (fact, nameof(ArrestChargeFact.DpsOffenseCode), typeof(Charge), nameof(Charge.DpsOffenseCode)),
    ];

    [Fact]
    public void Every_copied_column_is_at_least_as_long_as_its_source()
    {
        using var factory = new SqliteTestDbContextFactory(Guid.NewGuid());
        using var db = factory.CreateContext();

        var short_ = new List<string>();
        foreach (var (fact, column, source, sourceColumn) in Copies)
        {
            var copied = Length(db.Model, fact, column);
            var original = Length(db.Model, source, sourceColumn);
            if (copied is null || (original is { } needed && copied < needed) || (original is null && copied is not null))
                short_.Add($"{fact.Name}.{column} ({copied?.ToString() ?? "unbounded"}) < {source.Name}.{sourceColumn} ({original?.ToString() ?? "unbounded"})");
        }

        Assert.True(short_.Count == 0, "Fact columns shorter than what they copy: " + string.Join("; ", short_));
    }

    [Fact]
    public void An_officer_key_holds_the_longest_badge_with_its_prefix()
    {
        using var factory = new SqliteTestDbContextFactory(Guid.NewGuid());
        using var db = factory.CreateContext();

        var badge = Length(db.Model, typeof(CitationOfficerProfile), nameof(CitationOfficerProfile.BadgeOrIdentifier))!.Value;
        Assert.True(Length(db.Model, typeof(CitationFact), nameof(CitationFact.OfficerKey)) >= "badge:".Length + badge);
        Assert.True(Length(db.Model, typeof(CitationFact), nameof(CitationFact.OfficerKey)) >= "name:".Length + Guid.Empty.ToString("D").Length);
    }

    private static int? Length(IModel model, Type type, string property)
    {
        var entity = model.FindEntityType(type)
            ?? model.GetEntityTypes().Single(e => e.ClrType == type);
        var found = entity.FindProperty(property) ?? throw new InvalidOperationException($"{type.Name} has no column {property}.");
        return found.GetMaxLength();
    }
}
