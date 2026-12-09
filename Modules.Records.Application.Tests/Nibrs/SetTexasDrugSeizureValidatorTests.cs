using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Nibrs;

/// <summary>
/// The Texas drug seizure's field errors (roadmap 1.10N PR 5a, D17): what Segment 8 cannot hold is refused on its field,
/// as the save would refuse it, and a seizure the save takes passes.
/// </summary>
public sealed class SetTexasDrugSeizureValidatorTests
{
    private readonly SetTexasDrugSeizureValidator _validator = new();

    private IReadOnlyList<string> Errors(TexasDrugSeizure? seizure) =>
        _validator.Validate(new SetTexasDrugSeizureCommand(Guid.NewGuid(), seizure)).Errors.Select(e => e.PropertyName).Distinct().ToList();

    public static TheoryData<string, TexasDrugSeizure> Refused => new()
    {
        { "Seizure.MarijuanaFieldType", new TexasDrugSeizure { MarijuanaFieldType = 5, MarijuanaFieldCount = 1 } },
        { "Seizure.MarijuanaFieldCount", new TexasDrugSeizure { MarijuanaFieldType = 1, MarijuanaFieldCount = 10 } },
        { "Seizure.MarijuanaFieldCount", new TexasDrugSeizure { MarijuanaFieldType = 1 } },
        { "Seizure.MarijuanaFieldCount", new TexasDrugSeizure { MarijuanaFieldCount = 1 } },
        { "Seizure.MethamphetamineLabs", new TexasDrugSeizure { MethamphetamineLabs = 0 } },
        { "Seizure.AmphetamineLabs", new TexasDrugSeizure { AmphetamineLabs = 10 } },
        { "Seizure.P2pLabs", new TexasDrugSeizure { P2pLabs = -1 } },
        { "Seizure.PcpLabs", new TexasDrugSeizure { PcpLabs = 10 } },
        { "Seizure.CrackCocaineLabs", new TexasDrugSeizure { CrackCocaineLabs = 0 } },
        { "Seizure.OtherLabs", new TexasDrugSeizure { OtherLabs = 10 } },
        { "Seizure.Precursors", new TexasDrugSeizure { Precursors = null! } },
        { "Seizure.Precursors", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(1, "GM"), new TexasPrecursorChemical(2, " gm")] } },
        { "Seizure.Precursors", new TexasDrugSeizure { Precursors = [.. new[] { "GM", "KG", "OZ", "LB", "ML", "LT", "FO" }.Select(m => new TexasPrecursorChemical(1, m))] } },
        { "Seizure.Precursors[0].Quantity", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(0, "GM")] } },
        { "Seizure.Precursors[0].Quantity", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(10_000_000, "GM")] } },
        { "Seizure.Precursors[0].Measurement", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(1, "DU")] } },
        { "Seizure.Precursors[1].Measurement", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(1, "GM"), new TexasPrecursorChemical(1, null!)] } },
        { "Seizure.Precursors[1]", new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(1, "GM"), null!] } },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void What_segment_8_cannot_hold_is_refused_on_its_field(string field, TexasDrugSeizure seizure)
    {
        Assert.Equal([field], Errors(seizure));
        // The save refuses the same, so a request that reaches it some other way changes nothing either; only a null list,
        // which the save reads as none, is the validator's alone.
        if (seizure.Precursors is not null)
            Assert.Equal(TexasDrugSeizure.RefusalCode, Assert.Throws<DomainException>(() => seizure.Normalized()).Code);
    }

    [Fact]
    public void Each_precursor_is_refused_on_its_own_fields()
    {
        var seizure = new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(0, "GM"), new TexasPrecursorChemical(5, "DU")] };

        Assert.Equal(["Seizure.Precursors[0].Quantity", "Seizure.Precursors[1].Measurement"], Errors(seizure));
    }

    [Fact]
    public void A_seizure_the_save_takes_passes_and_so_do_null_and_nothing_entered()
    {
        var seizure = new TexasDrugSeizure
        {
            MarijuanaFieldType = 4, MarijuanaFieldCount = 9, MethamphetamineLabs = 1, OtherLabs = 9,
            Precursors = [.. new[] { "GM", "KG", "OZ", "LB", "ML", "GL" }.Select(m => new TexasPrecursorChemical(9_999_999, m.ToLowerInvariant()))],
        };

        Assert.Empty(Errors(seizure));
        Assert.NotNull(seizure.Normalized());
        Assert.Empty(Errors(null));
        Assert.Empty(Errors(new TexasDrugSeizure()));
    }

    [Fact]
    public void An_incident_is_required()
    {
        var result = _validator.Validate(new SetTexasDrugSeizureCommand(Guid.Empty, null));

        Assert.Equal(["IncidentId"], result.Errors.Select(e => e.PropertyName));
    }
}
