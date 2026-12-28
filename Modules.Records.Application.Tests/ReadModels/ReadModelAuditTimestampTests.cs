using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.ReadModels;

/// <summary>
/// "Last updated" on a row is its record's: when the record was last modified, and when it was created while it has
/// no modification time (a record from before the audit stamped one). It is never the moment a projection ran.
/// Each row is written from its record (<c>From</c>, <c>Refresh</c>), so the rule is tested there.
/// </summary>
public sealed class ReadModelAuditTimestampTests
{
    private static readonly DateTime CreatedAt = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime ModifiedAt = new(2026, 3, 4, 9, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void An_incidents_row_shows_when_the_incident_was_created_until_it_is_modified()
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { IncidentNum = "INC-10018", LocalNum = "", Description = "Test", CFSNum = "" },
        });
        Stamp(incident, CreatedAt, modifiedAt: null);

        var row = IncidentReadModel.From(incident, arrestCount: 1, citationCount: 0);
        Assert.Equal(CreatedAt, row.CreatedAtUtc);
        Assert.Equal(CreatedAt, row.UpdatedAtUtc);

        Stamp(incident, CreatedAt, ModifiedAt);
        row.Refresh(incident, arrestCount: 1, citationCount: 0);
        Assert.Equal(ModifiedAt, row.UpdatedAtUtc);
    }

    [Fact]
    public void An_arrests_row_shows_when_the_arrest_was_created_until_it_is_modified()
    {
        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), CreatedAt, "AR-20018");
        Stamp(arrest, CreatedAt, modifiedAt: null);

        var row = ArrestReadModel.From(arrest, "/mugshots/test.jpg");
        Assert.Equal(CreatedAt, row.CreatedAtUtc);
        Assert.Equal(CreatedAt, row.UpdatedAtUtc);

        Stamp(arrest, CreatedAt, ModifiedAt);
        row.Refresh(arrest, "/mugshots/test.jpg");
        Assert.Equal(ModifiedAt, row.UpdatedAtUtc);
    }

    [Fact]
    public void A_citations_row_shows_when_the_citation_was_created_until_it_is_modified()
    {
        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Test citation", CreatedAt, "CT-30018");
        Stamp(citation, CreatedAt, modifiedAt: null);

        var row = CitationReadModel.From(citation);
        Assert.Equal(CreatedAt, row.CreatedAtUtc);
        Assert.Equal(CreatedAt, row.UpdatedAtUtc);

        Stamp(citation, CreatedAt, ModifiedAt);
        row.Refresh(citation);
        Assert.Equal(ModifiedAt, row.UpdatedAtUtc);
    }

    [Fact]
    public void A_names_row_shows_when_the_name_was_created_until_it_is_modified()
    {
        var name = new Name(Guid.NewGuid(), Guid.NewGuid(), NameTypes.Person, "Example", "Taylor", null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null);
        Stamp(name, CreatedAt, modifiedAt: null);

        var row = NameReadModel.From(name, "/mugshots/name.jpg");
        Assert.Equal(CreatedAt, row.CreatedAtUtc);
        Assert.Equal(CreatedAt, row.UpdatedAtUtc);

        Stamp(name, CreatedAt, ModifiedAt);
        row.Refresh(name, "/mugshots/name.jpg");
        Assert.Equal(ModifiedAt, row.UpdatedAtUtc);
    }

    [Fact]
    public void A_locations_row_shows_when_the_location_was_created_until_it_is_modified()
    {
        var location = new LocationFactory().Create(Guid.NewGuid(), "Main St", "Springfield", "123");
        Stamp(location, CreatedAt, modifiedAt: null);

        var row = LocationReadModel.From(location);
        Assert.Equal(CreatedAt, row.CreatedAtUtc);
        Assert.Equal(CreatedAt, row.UpdatedAtUtc);

        Stamp(location, CreatedAt, ModifiedAt);
        row.Refresh(location);
        Assert.Equal(ModifiedAt, row.UpdatedAtUtc);
    }

    [Fact]
    public void A_narratives_row_shows_when_the_narrative_was_created_until_it_is_modified()
    {
        var narrative = new Narrative(Guid.NewGuid(), "Officer narrative", "Text");
        Stamp(narrative, CreatedAt, modifiedAt: null);

        var row = NarrativeReadModel.From(narrative);
        Assert.Equal(CreatedAt, row.CreatedAtUtc);
        Assert.Equal(CreatedAt, row.UpdatedAtUtc);

        Stamp(narrative, CreatedAt, ModifiedAt);
        row.Refresh(narrative);
        Assert.Equal(ModifiedAt, row.UpdatedAtUtc);
    }

    /// <summary>What the audit interceptor stamps at save in the application, set here without a database.</summary>
    private static void Stamp(AggregateRoot record, DateTime createdAt, DateTime? modifiedAt)
    {
        typeof(AggregateRoot).GetProperty(nameof(AggregateRoot.CreatedAt))!.SetValue(record, createdAt);
        typeof(AggregateRoot).GetProperty(nameof(AggregateRoot.ModifiedAt))!.SetValue(record, modifiedAt);
    }
}
