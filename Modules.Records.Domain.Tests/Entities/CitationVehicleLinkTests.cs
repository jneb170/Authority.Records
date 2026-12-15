using System.Text.Json;
using Authority.Records.Testing;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>The link between an issued citation's vehicle and a vehicle record (roadmap 1.9, D16).</summary>
public sealed class CitationVehicleLinkTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Citation = Guid.NewGuid();
    private static readonly Guid TexasId = Guid.NewGuid();
    private const string Plate = "QZX4417";

    private static CitationVehicleValues Read(string? plate = Plate, int? year = 2019) => new(plate, TexasId, "Toyota", year);

    [Fact]
    public void ByIndexer_Linked_HoldsTheValuesRead_AndRaisesALinkedEventNamingNoPlate()
    {
        var vehicleId = Guid.NewGuid();
        var link = CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Citation, Read(), CitationVehicleLinkStates.Linked, vehicleId, null);

        Assert.Equal(CitationVehicleLinkStates.Linked, link.State);
        Assert.Equal(vehicleId, link.VehicleId);
        Assert.Equal(CitationVehicleLinkers.Indexer, link.LinkedBy);
        Assert.Null(link.LinkedByUserId);
        Assert.Equal(Plate, link.PlateNumberRead);
        Assert.Equal(TexasId, link.PlateStateIdRead);
        Assert.Equal("Toyota", link.MakeRead);
        Assert.Equal(2019, link.ModelYearRead);
        Assert.Equal(Agency, link.AgencyId);

        var linked = Assert.IsType<CitationVehicleLinkedDomainEvent>(Assert.Single(link.DomainEvents));
        Assert.Equal((link.Id, Citation, vehicleId, CitationVehicleLinkers.Indexer, Guid.Empty),
            (linked.LinkId, linked.CitationId, linked.VehicleId, linked.LinkedBy, linked.UserId));
        AssertNoPlate(linked);
    }

    [Theory]
    [InlineData(CitationVehicleLinkStates.Ambiguous, CitationVehicleLinkReasons.Candidates)]
    [InlineData(CitationVehicleLinkStates.Failed, CitationVehicleLinkReasons.PlateStateMissing)]
    [InlineData(CitationVehicleLinkStates.NotIndexable, null)]
    [InlineData(CitationVehicleLinkStates.Off, null)]
    public void ByIndexer_AnotherState_NamesNoVehicle_AndRaisesAStateEvent(string state, string? reason)
    {
        var link = CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Citation, Read(), state, null, reason);

        Assert.Null(link.VehicleId);
        Assert.Equal(reason, link.FailureCode);
        var changed = Assert.IsType<CitationVehicleLinkStateChangedDomainEvent>(Assert.Single(link.DomainEvents));
        Assert.Equal((state, reason, CitationVehicleLinkers.Indexer), (changed.State, changed.FailureCode, changed.LinkedBy));
        AssertNoPlate(changed);
    }

    [Fact]
    public void A_state_and_its_vehicle_and_reason_must_agree()
    {
        Assert.Throws<ArgumentException>(() =>
            CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Citation, Read(), CitationVehicleLinkStates.Linked, null, null));
        Assert.Throws<ArgumentException>(() =>
            CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Citation, Read(), CitationVehicleLinkStates.Off, Guid.NewGuid(), null));
        Assert.Throws<ArgumentException>(() =>
            CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Citation, Read(), CitationVehicleLinkStates.Ambiguous, null, null));
        Assert.Throws<ArgumentException>(() =>
            CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Citation, Read(), CitationVehicleLinkStates.NotIndexable, null, "candidates"));
        Assert.Throws<ArgumentException>(() =>
            CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Citation, Read(), CitationVehicleLinkStates.Pending, null, null));
        Assert.Throws<ArgumentException>(() =>
            CitationVehicleLink.ByIndexer(Guid.Empty, Agency, Citation, Read(), CitationVehicleLinkStates.Off, null, null));
        Assert.Throws<ArgumentException>(() =>
            CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Guid.Empty, Read(), CitationVehicleLinkStates.Off, null, null));
    }

    [Fact]
    public void Index_TheSameOutcomeAgain_UpdatesTheValuesRead_AndRaisesNothing()
    {
        var vehicleId = Guid.NewGuid();
        var link = CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Citation, Read(), CitationVehicleLinkStates.Linked, vehicleId, null);
        link.ClearDomainEvents();

        link.Index(Read(year: 2020), CitationVehicleLinkStates.Linked, vehicleId, null);

        Assert.Empty(link.DomainEvents);
        Assert.Equal(2020, link.ModelYearRead);
    }

    [Fact]
    public void LinkByUser_TakesTheLinkFromTheIndexer_WhichThenCannotChangeIt()
    {
        var link = CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Citation, Read(), CitationVehicleLinkStates.Ambiguous, null,
            CitationVehicleLinkReasons.Candidates);
        link.ClearDomainEvents();
        var userId = Guid.NewGuid();
        var vehicleId = Guid.NewGuid();

        link.LinkByUser(Read(), vehicleId, userId);

        Assert.True(link.IsUsers);
        Assert.Equal((CitationVehicleLinkStates.Linked, vehicleId, (string?)null, userId),
            (link.State, link.VehicleId, link.FailureCode, link.LinkedByUserId));
        var linked = Assert.IsType<CitationVehicleLinkedDomainEvent>(Assert.Single(link.DomainEvents));
        Assert.Equal((CitationVehicleLinkers.User, userId), (linked.LinkedBy, linked.UserId));

        var refused = Assert.Throws<DomainException>(() =>
            link.Index(Read(), CitationVehicleLinkStates.Linked, Guid.NewGuid(), null));
        Assert.Equal("citation.vehicle-link.user", refused.Code);
        Assert.Equal(vehicleId, link.VehicleId);
    }

    [Fact]
    public void ByUser_LinksWithTheUserNamed()
    {
        var userId = Guid.NewGuid();
        var vehicleId = Guid.NewGuid();
        var link = CitationVehicleLink.ByUser(Jurisdiction, Agency, Citation, Read(), vehicleId, userId);

        Assert.Equal((CitationVehicleLinkStates.Linked, CitationVehicleLinkers.User, (Guid?)userId),
            (link.State, link.LinkedBy, link.LinkedByUserId));
        Assert.IsType<CitationVehicleLinkedDomainEvent>(Assert.Single(link.DomainEvents));
    }

    [Fact]
    public void HandBack_MakesItPendingForTheIndexer_Once()
    {
        var userId = Guid.NewGuid();
        var link = CitationVehicleLink.ByUser(Jurisdiction, Agency, Citation, Read(), Guid.NewGuid(), userId);
        link.ClearDomainEvents();

        link.HandBack(userId);
        link.HandBack(userId);

        Assert.Equal(CitationVehicleLinkStates.Pending, link.State);
        Assert.Null(link.VehicleId);
        Assert.False(link.IsUsers);
        Assert.Null(link.LinkedByUserId);
        var changed = Assert.IsType<CitationVehicleLinkStateChangedDomainEvent>(Assert.Single(link.DomainEvents));
        Assert.Equal((CitationVehicleLinkStates.Pending, userId), (changed.State, changed.UserId));

        // The indexer may take it again.
        link.Index(Read(), CitationVehicleLinkStates.NotIndexable, null, null);
        Assert.Equal(CitationVehicleLinkStates.NotIndexable, link.State);
    }

    [Fact]
    public void A_link_is_never_deleted()
    {
        var link = CitationVehicleLink.ByIndexer(Jurisdiction, Agency, Citation, Read(), CitationVehicleLinkStates.Off, null, null);
        Assert.Equal("citation.vehicle-link.delete", Assert.Throws<DomainException>(() => link.SoftDelete(Guid.NewGuid())).Code);
        Assert.False(link.IsDeleted);
    }

    private static void AssertNoPlate(object domainEvent)
    {
        var json = JsonSerializer.Serialize(domainEvent, domainEvent.GetType());
        IdentifierLeakAssert.NotInJson(json, Plate, "Toyota", "2019");
    }
}
