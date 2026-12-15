using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// A charge newly linked by the arrest page's save or the citation page's save is in effect on the record's date
/// (the arrest's date, the citation's issue date): one in effect that day links, one not yet or no longer in effect is
/// refused with <c>charge.not-in-effect</c> and nothing is linked. The incident's save is in
/// <see cref="ChargeInEffectFlowTests"/>. Dates are fixed, never the clock's.
/// </summary>
public sealed class ChargeInEffectPageSaveTests : MasterIndexHarness
{
    private static readonly DateTime RecordDate = new(2026, 6, 15, 12, 0, 0);

    private async Task<Guid> ChargeAsync(string code, DateOnly from, DateOnly? nextListFrom = null)
    {
        var charge = Charge.FromDpsList(JurisdictionId, AgencyA, code, "TEST OFFENSE " + code, "PC", "42.01",
            OffenseLevel.ClassCMisdemeanor, 1, from);
        if (nextListFrom is { } next)
            charge.EndEffectivePeriod(next);
        await using var db = CreateDb();
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    /// <summary>An earlier list, so the start of a row added after it is known.</summary>
    private async Task FirstListAsync()
    {
        await using var db = CreateDb();
        db.Charges.Add(Charge.FromDpsList(JurisdictionId, AgencyA, "99990001", "EARLIER LIST ROW", "PC", "42.02",
            OffenseLevel.ClassCMisdemeanor, 1, new DateOnly(2023, 9, 1)));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> ArrestAsync()
    {
        var nameId = await CreateNameAsync("INEFFECT", "PAT", new DateTime(1980, 1, 1));
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId, RecordDate, "A26-0801", null);
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private async Task<Guid> CitationAsync()
    {
        await using var db = CreateDb();
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", RecordDate, "CT-0801");
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return citation.Id;
    }

    private async Task SaveArrestAsync(Guid arrestId, params Guid[] add)
    {
        Arrest arrest;
        await using (var db = CreateDb())
            arrest = await db.Arrests.SingleAsync(a => a.Id == arrestId);
        await Send(Versioned(new SaveArrestPageCommand(arrestId, arrest.NameId!.Value, arrest.ArrestedAt, null, arrest.ArrestNum,
            ChargeIdsToAdd: add)));
    }

    private async Task SaveCitationAsync(Guid citationId, params Guid[] add)
    {
        Citation citation;
        await using (var db = CreateDb())
            citation = await db.Citations.SingleAsync(c => c.Id == citationId);
        await Send(Versioned(new SaveCitationPageCommand(citationId, null, citation.Description, citation.IssueDate, null,
            citation.CitationNum, ChargeIdsToAdd: add)));
    }

    [Fact]
    public async Task The_arrest_save_links_a_charge_in_effect_on_the_arrest_date()
    {
        await FirstListAsync();
        var arrestId = await ArrestAsync();
        var chargeId = await ChargeAsync("99990002", new DateOnly(2026, 1, 1));

        await SaveArrestAsync(arrestId, chargeId);

        await using var db = CreateDb();
        Assert.True(await db.ArrestChargeLinks.AnyAsync(l => l.ArrestId == arrestId && l.ChargeId == chargeId));
    }

    [Fact]
    public async Task The_arrest_save_refuses_a_charge_not_yet_in_effect()
    {
        await FirstListAsync();
        var arrestId = await ArrestAsync();
        var chargeId = await ChargeAsync("99990003", new DateOnly(2026, 9, 1));

        var ex = await Assert.ThrowsAsync<DomainException>(() => SaveArrestAsync(arrestId, chargeId));

        Assert.Equal("charge.not-in-effect", ex.Code);
        Assert.Contains("2026-06-15", ex.Message);
        Assert.Contains("arrest", ex.Message);
        await using var db = CreateDb();
        Assert.False(await db.ArrestChargeLinks.AnyAsync(l => l.ArrestId == arrestId));
    }

    [Fact]
    public async Task The_arrest_save_refuses_a_charge_no_longer_in_effect()
    {
        var arrestId = await ArrestAsync();
        var chargeId = await ChargeAsync("99990004", new DateOnly(2019, 9, 1), nextListFrom: new DateOnly(2025, 9, 1));

        var ex = await Assert.ThrowsAsync<DomainException>(() => SaveArrestAsync(arrestId, chargeId));

        Assert.Equal("charge.not-in-effect", ex.Code);
        Assert.Contains("to 2025-08-31", ex.Message);
        await using var db = CreateDb();
        Assert.False(await db.ArrestChargeLinks.AnyAsync(l => l.ArrestId == arrestId));
    }

    [Fact]
    public async Task The_citation_save_links_a_charge_in_effect_on_the_issue_date()
    {
        await FirstListAsync();
        var citationId = await CitationAsync();
        var chargeId = await ChargeAsync("99990005", new DateOnly(2026, 1, 1));

        await SaveCitationAsync(citationId, chargeId);

        await using var db = CreateDb();
        Assert.True(await db.CitationChargeLinks.AnyAsync(l => l.CitationId == citationId && l.ChargeId == chargeId));
    }

    [Fact]
    public async Task The_citation_save_refuses_a_charge_not_yet_in_effect()
    {
        await FirstListAsync();
        var citationId = await CitationAsync();
        var chargeId = await ChargeAsync("99990006", new DateOnly(2026, 9, 1));

        var ex = await Assert.ThrowsAsync<DomainException>(() => SaveCitationAsync(citationId, chargeId));

        Assert.Equal("charge.not-in-effect", ex.Code);
        Assert.Contains("2026-06-15", ex.Message);
        Assert.Contains("citation", ex.Message);
        await using var db = CreateDb();
        Assert.False(await db.CitationChargeLinks.AnyAsync(l => l.CitationId == citationId));
    }

    [Fact]
    public async Task The_citation_save_refuses_a_charge_no_longer_in_effect()
    {
        var citationId = await CitationAsync();
        var chargeId = await ChargeAsync("99990007", new DateOnly(2019, 9, 1), nextListFrom: new DateOnly(2025, 9, 1));

        var ex = await Assert.ThrowsAsync<DomainException>(() => SaveCitationAsync(citationId, chargeId));

        Assert.Equal("charge.not-in-effect", ex.Code);
        Assert.Contains("to 2025-08-31", ex.Message);
        await using var db = CreateDb();
        Assert.False(await db.CitationChargeLinks.AnyAsync(l => l.CitationId == citationId));
    }

    // The rule is inclusive at both ends (ChargeEffectivePeriods.IsEffectiveOn): EffectiveFrom <= the date <= EffectiveTo.
    // A DPS row's EffectiveTo is the day before the next list's start, so a next list starting the day after the
    // record's date leaves the row in effect on it, and one starting on it does not. 2026-06-15 is RecordDate.
    public static TheoryData<string, string?, string?, bool> BoundaryDays => new()
    {
        { "99990011", "2026-06-15", null, true },          // EffectiveFrom is the record's date
        { "99990012", "2026-06-16", null, false },         // EffectiveFrom is the day after
        { "99990013", "2026-01-01", "2026-06-16", true },  // next list starts the day after: EffectiveTo is the record's date
        { "99990014", "2026-01-01", "2026-06-15", false }, // next list starts on the date: EffectiveTo is the day before
    };

    [Theory]
    [MemberData(nameof(BoundaryDays))]
    public async Task The_arrest_save_takes_the_boundary_days_of_the_effective_period(string code, string from, string? nextList, bool accepted)
    {
        await FirstListAsync();
        var arrestId = await ArrestAsync();
        var chargeId = await ChargeAsync(code, DateOnly.Parse(from), nextList is null ? null : DateOnly.Parse(nextList));

        if (accepted)
        {
            await SaveArrestAsync(arrestId, chargeId);
            await using var db = CreateDb();
            Assert.True(await db.ArrestChargeLinks.AnyAsync(l => l.ArrestId == arrestId && l.ChargeId == chargeId));
        }
        else
        {
            var ex = await Assert.ThrowsAsync<DomainException>(() => SaveArrestAsync(arrestId, chargeId));
            Assert.Equal("charge.not-in-effect", ex.Code);
            await using var db = CreateDb();
            Assert.False(await db.ArrestChargeLinks.AnyAsync(l => l.ArrestId == arrestId));
        }
    }

    [Theory]
    [MemberData(nameof(BoundaryDays))]
    public async Task The_citation_save_takes_the_boundary_days_of_the_effective_period(string code, string from, string? nextList, bool accepted)
    {
        await FirstListAsync();
        var citationId = await CitationAsync();
        var chargeId = await ChargeAsync(code, DateOnly.Parse(from), nextList is null ? null : DateOnly.Parse(nextList));

        if (accepted)
        {
            await SaveCitationAsync(citationId, chargeId);
            await using var db = CreateDb();
            Assert.True(await db.CitationChargeLinks.AnyAsync(l => l.CitationId == citationId && l.ChargeId == chargeId));
        }
        else
        {
            var ex = await Assert.ThrowsAsync<DomainException>(() => SaveCitationAsync(citationId, chargeId));
            Assert.Equal("charge.not-in-effect", ex.Code);
            await using var db = CreateDb();
            Assert.False(await db.CitationChargeLinks.AnyAsync(l => l.CitationId == citationId));
        }
    }
}
