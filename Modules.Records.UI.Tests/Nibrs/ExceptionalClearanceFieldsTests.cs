using Bunit;
using Modules.Records.UI.Components;
using Modules.Records.UI.ViewModels;

namespace Modules.Records.UI.Tests.Nibrs;

/// <summary>
/// The exceptional clearance's fields (NIBRS DE 4 and DE 5) on the classic incident's NIBRS section, kept from the
/// removed classic case page's tests (classic retirement B17): the five reasons, the four conditions, the date no later
/// than the agency's today, and each field editing the form.
/// </summary>
public sealed class ExceptionalClearanceFieldsTests : IDisposable
{
    private readonly BunitContext _context = new();

    [Fact]
    public void The_clearance_fields_list_the_five_reasons_and_the_four_conditions_and_edit_the_form()
    {
        var form = new ExceptionalClearanceForm();
        var fields = _context.Render<ExceptionalClearanceFields>(p => p
            .Add(c => c.Form, form)
            .Add(c => c.IdPrefix, "test-clearance")
            .Add(c => c.Today, new DateOnly(2026, 11, 20)));

        Assert.Equal(["", "A", "B", "C", "D", "E"], fields.FindAll("#test-clearance-code option").Select(o => o.GetAttribute("value") ?? "").ToArray());
        Assert.Equal(4, fields.FindAll("[data-testid=clearance-conditions] li").Count);
        Assert.Equal("2026-11-20", fields.Find("#test-clearance-date").GetAttribute("max"));
        Assert.Equal("test-clearance-conditions", fields.Find("label.form-check-label").GetAttribute("for"));

        fields.Find("#test-clearance-code").Change("D");
        fields.Find("#test-clearance-date").Change("2026-11-18");
        fields.Find("#test-clearance-conditions").Change(true);
        Assert.Equal(("D", new DateOnly(2026, 11, 18), true), (form.Code, form.Date, form.ConditionsConfirmed));
    }

    public void Dispose() => _context.Dispose();
}
