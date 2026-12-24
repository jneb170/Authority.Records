using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>What an entry on a record's access list lets past, and what a record made from a restricted one takes of it (roadmap 1.17, A9).</summary>
public sealed class RecordAccessListEntryTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Unit = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);

    /// <summary>A unit named by hand, or the entry a unit's default restriction wrote, let past that category alone.</summary>
    private static RecordAccessListEntry UnitEntry(RecordRestrictions? limitedTo) => limitedTo is { } category
        ? RecordAccessListEntry.ForUnitDefault(Jurisdiction, Agency, RestrictableRecordTypes.Incident, Guid.NewGuid(), Unit, category, Guid.NewGuid(), Now)
        : RecordAccessListEntry.ForUnit(Jurisdiction, Agency, RestrictableRecordTypes.Incident, Guid.NewGuid(), Unit, Guid.NewGuid(), Now);

    [Theory]
    [InlineData(null, RecordRestrictions.Sensitive, RecordRestrictions.Sensitive)]
    [InlineData(null, RecordRestrictions.Sensitive | RecordRestrictions.Juvenile, RecordRestrictions.Sensitive | RecordRestrictions.Juvenile)]
    [InlineData(RecordRestrictions.Sensitive, RecordRestrictions.Sensitive | RecordRestrictions.Juvenile, RecordRestrictions.Sensitive)]
    public void A_copy_names_the_same_unit_on_the_other_record_and_lets_it_past_what_it_does_here_and_no_more(
        RecordRestrictions? limitedTo, RecordRestrictions carried, RecordRestrictions past)
    {
        var entry = UnitEntry(limitedTo);
        var contact = Guid.NewGuid();

        var copy = entry.CopyTo(RestrictableRecordTypes.FieldContact, contact, carried, Now.AddDays(1))!;

        Assert.NotEqual(entry.Id, copy.Id);
        Assert.Equal((RestrictableRecordTypes.FieldContact, contact), (copy.RecordType, copy.RecordId));
        Assert.Equal((entry.JurisdictionId, entry.AgencyId, entry.UserId, entry.UnitId, entry.AddedBy, (int?)past),
            (copy.JurisdictionId, copy.AgencyId, copy.UserId, copy.UnitId, copy.AddedBy, copy.LimitedTo));
        Assert.NotEqual(contact, entry.RecordId);
    }

    [Fact]
    public void An_entry_that_lets_its_unit_past_nothing_the_record_carries_is_not_copied()
        => Assert.Null(UnitEntry(RecordRestrictions.Sensitive).CopyTo(RestrictableRecordTypes.FieldContact, Guid.NewGuid(), RecordRestrictions.Internal, Now));

    [Fact]
    public void A_limited_entry_is_let_past_another_category_beside_its_own_and_an_unlimited_one_stays_unlimited()
    {
        var limited = UnitEntry(RecordRestrictions.Sensitive);
        limited.AlsoPast(RecordRestrictions.Internal);
        Assert.Equal((int)(RecordRestrictions.Sensitive | RecordRestrictions.Internal), limited.LimitedTo);

        var unlimited = UnitEntry(null);
        unlimited.AlsoPast(RecordRestrictions.Internal);
        Assert.Null(unlimited.LimitedTo);
    }

    [Fact]
    public void A_lifted_category_leaves_a_limited_entry_which_ends_when_nothing_is_left_and_an_unlimited_one_as_it_is()
    {
        var limited = UnitEntry(RecordRestrictions.Sensitive);
        limited.AlsoPast(RecordRestrictions.Internal);
        Assert.True(limited.NoLongerPast(RecordRestrictions.Internal));
        Assert.Equal((int)RecordRestrictions.Sensitive, limited.LimitedTo);
        Assert.False(limited.NoLongerPast(RecordRestrictions.Sensitive));

        var unlimited = UnitEntry(null);
        Assert.True(unlimited.NoLongerPast(RecordRestrictions.Sensitive));
        Assert.Null(unlimited.LimitedTo);
    }
}
