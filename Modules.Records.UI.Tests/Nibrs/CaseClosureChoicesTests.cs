using Bunit;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Helpers;
using Modules.Records.UI.ViewModels;

namespace Modules.Records.UI.Tests.Nibrs;

/// <summary>
/// The classic case page's close dialog (roadmap 1.2 PR 7a): "Cleared by exceptional means" is offered to whoever the
/// server lets close or ask to close that way, and sent as a request by anyone who may not clear the incident.
/// </summary>
public sealed class CaseClosureChoicesTests : IDisposable
{
    private readonly BunitContext _context = new();

    private static string[] Codes(bool? arrest, bool canClear, bool isPrimary) =>
        CaseClosureChoices.For(arrest, canClear, isPrimary).Select(c => c.Code).ToArray();

    [Fact]
    public void Cleared_exceptionally_is_offered_to_a_holder_of_the_clearance_permission_or_to_the_primary_investigator()
    {
        Assert.Contains(CaseDispositions.ClearedExceptionally, Codes(arrest: false, canClear: true, isPrimary: false));
        Assert.Contains(CaseDispositions.ClearedExceptionally, Codes(arrest: false, canClear: false, isPrimary: true));
        Assert.DoesNotContain(CaseDispositions.ClearedExceptionally, Codes(arrest: false, canClear: false, isPrimary: false));
    }

    [Fact]
    public void Cleared_exceptionally_is_not_offered_once_the_incident_is_voided_archived_or_deleted()
    {
        // The server refuses the closure and the request alike (Incident.EnsureClearanceMayChange).
        var codes = CaseClosureChoices.For(false, canClear: true, isPrimary: true, incidentMayBeCleared: false).Select(c => c.Code).ToArray();
        Assert.DoesNotContain(CaseDispositions.ClearedExceptionally, codes);
        Assert.Contains(CaseDispositions.ProsecutionDeclined, codes);
    }

    [Fact]
    public void Cleared_by_arrest_needs_a_linked_arrest_the_reader_may_see_and_intake_is_never_offered()
    {
        Assert.Contains(CaseDispositions.ClearedByArrest, Codes(arrest: true, canClear: true, isPrimary: true));
        Assert.DoesNotContain(CaseDispositions.ClearedByArrest, Codes(arrest: false, canClear: true, isPrimary: true));
        Assert.DoesNotContain(CaseDispositions.ClearedByArrest, Codes(arrest: null, canClear: true, isPrimary: true));
        Assert.DoesNotContain(CaseDispositions.ClosedAtIntake, Codes(arrest: true, canClear: true, isPrimary: true));
    }

    [Fact]
    public void Without_the_clearance_permission_the_primary_investigator_asks_even_under_self_approval()
    {
        // Self-approval (the agency does not have the primary ask): a holder closes in one step, anyone else asks.
        Assert.False(CaseClosureChoices.AsksForApproval(mustAsk: false, CaseDispositions.ClearedExceptionally, canClear: true));
        Assert.True(CaseClosureChoices.AsksForApproval(mustAsk: false, CaseDispositions.ClearedExceptionally, canClear: false));
        // Any other disposition follows the agency's setting alone.
        Assert.False(CaseClosureChoices.AsksForApproval(mustAsk: false, CaseDispositions.ProsecutionDeclined, canClear: false));
        Assert.True(CaseClosureChoices.AsksForApproval(mustAsk: true, CaseDispositions.ProsecutionDeclined, canClear: true));
    }

    [Fact]
    public void A_supervisor_without_the_clearance_permission_may_send_back_a_clearance_request_but_not_approve_it()
    {
        // Neither works the case nor asked: stands apart, but approving a clearance needs incident.clear.
        var apart = CaseClosureChoices.StandsApart(isSupervisor: true, selfApproval: false, isPrimary: false, isRequester: false);
        Assert.True(apart);
        Assert.False(CaseClosureChoices.MayApprove(apart, clearanceAsked: true, canClear: false));
        Assert.True(CaseClosureChoices.MayApprove(apart, clearanceAsked: true, canClear: true));
        Assert.True(CaseClosureChoices.MayApprove(apart, clearanceAsked: false, canClear: false));
        Assert.True(CaseClosureChoices.MayReturn(isSupervisor: true, isRequester: false));
    }

    [Fact]
    public void Approving_follows_the_agencys_approval_setting_and_returning_only_excludes_the_requester()
    {
        Assert.False(CaseClosureChoices.StandsApart(isSupervisor: false, selfApproval: true, isPrimary: false, isRequester: false));
        Assert.False(CaseClosureChoices.StandsApart(isSupervisor: true, selfApproval: false, isPrimary: true, isRequester: false));
        Assert.False(CaseClosureChoices.StandsApart(isSupervisor: true, selfApproval: false, isPrimary: false, isRequester: true));
        Assert.True(CaseClosureChoices.StandsApart(isSupervisor: true, selfApproval: true, isPrimary: true, isRequester: true));
        Assert.False(CaseClosureChoices.MayApprove(standsApart: false, clearanceAsked: false, canClear: true));

        // Case.ReturnClosureRequest refuses only the requester, whatever the approval setting.
        Assert.True(CaseClosureChoices.MayReturn(isSupervisor: true, isRequester: false));
        Assert.False(CaseClosureChoices.MayReturn(isSupervisor: true, isRequester: true));
        Assert.False(CaseClosureChoices.MayReturn(isSupervisor: false, isRequester: false));
    }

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
