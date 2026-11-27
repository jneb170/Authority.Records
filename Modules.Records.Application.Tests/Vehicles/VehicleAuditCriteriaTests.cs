using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Vehicles;

/// <summary>
/// The audit trail records each request's criteria (roadmap 1.4). A VIN, a plate, an owner-applied number and the
/// features text never reach it in the clear (roadmap 1.9, D21): they become tokens, or only "provided".
/// </summary>
public sealed class VehicleAuditCriteriaTests
{
    private const string Vin = "1HGCM82633A004352";

    private static VehicleDetailsInput Details() => new()
    {
        VinState = VehicleVinStates.Known,
        Vin = Vin,
        MakeCode = "HOND",
        OwnerAppliedNumber = "TXDL12345678",
        Features = "Dent in the driver's door, plate ZZZ999 taped in the window"
    };

    private static VehiclePlateInput Plate() => new("ZZZ999", "TX", false, 2027, false, null, null, null, null, null);

    [Fact]
    public void Create_Update_AndPlate_KeepTheNumbersOutOfTheCriteria()
    {
        var tokenizer = new NoAuditIdentifierTokenizer();
        var criteria = string.Join("\n",
            AuditCriteria.Serialize(new CreateVehicleCommand(Details(), Plate()), tokenizer),
            AuditCriteria.Serialize(new UpdateVehicleDetailsCommand(Guid.NewGuid(), Details()), tokenizer),
            AuditCriteria.Serialize(new RecordVehiclePlateCommand(Guid.NewGuid(), Plate()), tokenizer));

        foreach (var secret in new[] { Vin, "ZZZ999", "TXDL12345678", "driver's door" })
            Assert.DoesNotContain(secret, criteria, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HOND", criteria); // codes are kept: they say what was searched for or saved
    }

    [Fact]
    public void Searches_KeepTheNumbersOutOfTheCriteria_AndOutOfToString()
    {
        var tokenizer = new NoAuditIdentifierTokenizer();
        IReadOnlyList<object> requests =
        [
            new FindVehicleMatchesQuery(Vin, "ZZZ999", "TX", null, "TXDL12345678", "HOND"),
            new SearchVehiclesByPlateQuery("ZZZ99*", "TX"),
            new SearchVehiclesByVinQuery(Vin),
            new CreateVehicleCommand(Details(), Plate(), ReviewedMatchVehicleIds: [Guid.NewGuid()], NotDuplicateReason: "Different truck"),
        ];
        var criteria = string.Join("\n", requests.Select(r => AuditCriteria.Serialize(r, tokenizer)));
        var logged = string.Join("\n", requests.Select(r => r.ToString()));

        foreach (var secret in new[] { Vin, "ZZZ99", "TXDL12345678" })
        {
            Assert.DoesNotContain(secret, criteria, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secret, logged, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("HOND", criteria);
    }

    [Fact]
    public void StatusRemarksAndRemovalReasons_StayOutOfTheCriteria_AndOutOfToString()
    {
        var tokenizer = new NoAuditIdentifierTokenizer();
        IReadOnlyList<object> requests =
        [
            new RecordVehicleStatusCommand(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow.Date, Remarks: "Held for the lab, bay four"),
            new RemoveVehicleStatusCommand(Guid.NewGuid(), Guid.NewGuid(), "Logged against the wrong case"),
        ];
        var criteria = string.Join("\n", requests.Select(r => AuditCriteria.Serialize(r, tokenizer)));
        var logged = string.Join("\n", requests.Select(r => r.ToString()));

        foreach (var secret in new[] { "bay four", "wrong case" })
        {
            Assert.DoesNotContain(secret, criteria, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secret, logged, StringComparison.OrdinalIgnoreCase);
        }
    }
}
