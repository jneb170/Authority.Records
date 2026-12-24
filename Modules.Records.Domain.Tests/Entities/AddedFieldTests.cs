using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>A field an agency added to its reports (roadmap 4.11): what it refuses, and the events that say what changed.</summary>
public sealed class AddedFieldTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 24, 6, 0, 0, DateTimeKind.Utc);
    private static readonly AddedFieldRules Address = new(AddedFieldKind.IpAddress, "ReportingParty");

    private static AddedField New(string name = "Reporter's IP address", string? help = null, AddedFieldRules? rules = null, int position = 1) =>
        AddedField.Create(Jurisdiction, Agency, name, help, rules ?? Address, position, Now);

    private static AddedField Standing(string name = "Reporter's IP address", string? help = null, AddedFieldRules? rules = null, int position = 1)
    {
        var field = New(name, help, rules, position);
        field.ClearDomainEvents();
        return field;
    }

    [Fact]
    public void A_new_field_is_switched_off_and_says_once_what_it_asks()
    {
        var field = New("  Reporter's IP address ", "  Where the report was sent from.  ");

        Assert.Equal(("Reporter's IP address", "Where the report was sent from."), (field.Name, field.Wording.Help));
        Assert.False(field.IsActive);
        Assert.Equal(Address, field.Rules);
        Assert.Equal((AddedFieldLimits.IncidentRecordType, Jurisdiction, Agency), (field.RecordType, field.JurisdictionId, field.AgencyId));
        var wording = Assert.Single(field.Versions);
        Assert.Equal((field.Id, Jurisdiction, Agency, Now), (wording.AddedFieldId, wording.JurisdictionId, wording.AgencyId, wording.FromUtc));
        var saved = Assert.IsType<AddedFieldSavedDomainEvent>(Assert.Single(field.DomainEvents));
        Assert.Equal((true, "Reporter's IP address", Address), (saved.Created, saved.FieldName, saved.Rules));
        Assert.Equal((null, null), (saved.PreviousFieldName, saved.PreviousRules));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A \"quoted\" name")]
    [InlineData("Two\nlines")]
    [InlineData("Hidden\u202Eorder")]
    public void A_name_that_is_empty_or_holds_what_the_audit_log_cannot_is_refused(string name) =>
        Assert.Equal("added-field.name", Assert.Throws<DomainException>(() => New(name)).Code);

    [Fact]
    public void Names_and_help_have_a_longest_length()
    {
        Assert.Equal("added-field.name", Assert.Throws<DomainException>(() => New(new string('n', AddedFieldLimits.NameMaxLength + 1))).Code);
        Assert.Equal("added-field.help", Assert.Throws<DomainException>(() => New(help: new string('h', AddedFieldLimits.HelpMaxLength + 1))).Code);
        Assert.Null(New(new string('n', AddedFieldLimits.NameMaxLength), "  ").Wording.Help);
    }

    [Theory]
    [InlineData("IP address", "ip  Address", true)]
    [InlineData("Reporter's IP", "REPORTER\u2019S IP", true)]
    [InlineData("Café", "Cafe\u0301", true)]
    [InlineData("Case number", "Case\uFE0F number", true)]
    [InlineData("Café", "Cafe\uFE0F\u0301", true)]
    [InlineData("Case number", "\u845B\U000E0100 Case number", false)]
    [InlineData("\u845B number", "\u845B\U000E0100 number", true)]
    [InlineData("IP address", "IP addresses", false)]
    public void Case_spacing_and_marks_that_draw_nothing_do_not_make_another_name(string one, string other, bool same) =>
        Assert.Equal(same, AddedFieldLimits.Fold(one) == AddedFieldLimits.Fold(other));

    [Fact]
    public void The_longest_names_folded_form_fits_its_column()
    {
        // One character that composing makes three of: the worst there is.
        var name = new string('\uFB2C', AddedFieldLimits.NameMaxLength);
        Assert.Null(AddedFieldLimits.NameRefusal(name));
        Assert.InRange(New(name).FoldedName.Length, 1, AddedFieldLimits.FoldedNameMaxLength);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_locked_or_restricted_field_cannot_be_required(bool locked, bool restricted)
    {
        var rules = Address with { IsLocked = locked, IsRestricted = restricted, IsRequired = true };

        Assert.Equal("added-field.required", Assert.Throws<DomainException>(() => New(rules: rules)).Code);
        var field = Standing(rules: Address with { IsRequired = true });
        Assert.Equal("added-field.required", Assert.Throws<DomainException>(() => field.Update(field.Name, null, rules, Now)).Code);
        Assert.Empty(field.DomainEvents);
    }

    [Fact]
    public void A_kind_that_is_not_one_is_refused() =>
        Assert.Equal("added-field.kind", Assert.Throws<DomainException>(() => New(rules: new((AddedFieldKind)99))).Code);

    [Fact]
    public void A_change_says_what_changed_and_what_it_was()
    {
        var field = Standing();
        var rules = new AddedFieldRules(AddedFieldKind.ReferenceNumber, null, IsLocked: true, IsRestricted: true, Prints: false);

        field.Update("Portal report number", "From the portal.", rules, Now.AddHours(1));

        Assert.Equal(("Portal report number", "From the portal.", rules), (field.Name, field.Wording.Help, field.Rules));
        Assert.Equal(AddedFieldLimits.Fold("Portal report number"), field.FoldedName);
        // While no report has an answer the wording there is changes, and no second one is made.
        Assert.Equal(Now, Assert.Single(field.Versions).FromUtc);
        var saved = Assert.IsType<AddedFieldSavedDomainEvent>(Assert.Single(field.DomainEvents));
        Assert.Equal((false, "Reporter's IP address", true), (saved.Created, saved.PreviousFieldName, saved.HelpChanged));
        Assert.Equal((rules, Address), (saved.Rules, saved.PreviousRules));
    }

    [Fact]
    public void A_change_of_one_thing_names_no_other()
    {
        var field = Standing();

        field.Update(field.Name, null, Address with { IsLocked = true }, Now);

        var saved = Assert.IsType<AddedFieldSavedDomainEvent>(Assert.Single(field.DomainEvents));
        Assert.Equal((null, false, Address), (saved.PreviousFieldName, saved.HelpChanged, saved.PreviousRules));
    }

    [Fact]
    public void A_save_that_changes_nothing_records_nothing()
    {
        var field = Standing(help: "Help", rules: Address with { IsRequired = true });
        var version = field.Version;

        field.Update(" Reporter's IP address ", " Help ", field.Rules, Now.AddDays(1));

        Assert.Empty(field.DomainEvents);
        Assert.Equal((version, Now), (field.Version, field.RequiredFromUtc));
    }

    [Fact]
    public void Required_counts_from_when_it_was_chosen_and_starts_anew_when_taken_off_and_put_on()
    {
        var required = Address with { IsRequired = true };
        var field = Standing();
        Assert.Null(field.RequiredFromUtc);

        field.Update(field.Name, null, required, Now.AddDays(1));
        field.Update(field.Name, "Help", required, Now.AddDays(2));
        Assert.Equal(Now.AddDays(1), field.RequiredFromUtc);

        field.Update(field.Name, "Help", Address, Now.AddDays(3));
        field.Update(field.Name, "Help", required, Now.AddDays(4));
        Assert.Equal(Now.AddDays(4), field.RequiredFromUtc);
    }

    [Fact]
    public void Switching_on_what_is_on_records_nothing()
    {
        var field = Standing();

        field.SetActive(true);
        field.SetActive(true);
        field.SetActive(false);

        Assert.Equal([true, false], field.DomainEvents.Cast<AddedFieldActiveChangedDomainEvent>().Select(e => e.IsActive));
    }

    [Theory]
    // One field taken to the top, or to the end, is one move, though the others all stand elsewhere now.
    [InlineData("DABC", "D:4>1")]
    [InlineData("BCDA", "A:1>4")]
    [InlineData("ACBD", "B:2>3")]
    [InlineData("ABCD", "")]
    [InlineData("DCBA", "C:3>2 B:2>3 A:1>4")]
    public void An_order_is_recorded_on_the_fewest_fields_that_explain_it(string wanted, string moves)
    {
        // Two added at one moment stand on one place: what counts is the order they are listed in.
        AddedField[] standing = [Standing("A", position: 1), Standing("B", position: 1), Standing("C", position: 5), Standing("D", position: 9)];

        AddedField.PutInOrder(standing, wanted.Select(name => standing.Single(f => f.Name == name.ToString()).Id).ToList());

        Assert.Equal(wanted, string.Concat(standing.OrderBy(f => f.Position).Select(f => f.Name)));
        Assert.Equal([1, 2, 3, 4], standing.Select(f => f.Position).Order());
        var said = standing.SelectMany(f => f.DomainEvents).Cast<AddedFieldMovedDomainEvent>().OrderBy(e => e.To).Select(e => $"{e.FieldName}:{e.From}>{e.To}");
        Assert.Equal(moves, string.Join(' ', said));
    }

    [Fact]
    public void An_order_names_each_field_once()
    {
        AddedField[] standing = [Standing("A"), Standing("B")];

        Assert.Throws<ArgumentException>(() => AddedField.PutInOrder(standing, [standing[0].Id]));
        Assert.Throws<ArgumentException>(() => AddedField.PutInOrder(standing, [standing[0].Id, standing[0].Id]));
        Assert.Throws<ArgumentException>(() => AddedField.PutInOrder(standing, [standing[0].Id, Guid.NewGuid()]));
    }

    [Fact]
    public void A_deletion_keeps_the_name_in_what_it_records()
    {
        var field = Standing();
        field.MarkDeleted();
        Assert.Equal("Reporter's IP address", Assert.IsType<AddedFieldDeletedDomainEvent>(Assert.Single(field.DomainEvents)).FieldName);
    }
}
