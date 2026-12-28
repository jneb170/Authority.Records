using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed partial class CaseTests
{
    private static readonly Guid Defendant = Guid.NewGuid();
    private static readonly Guid CountyAttorney = Guid.NewGuid();
    private static readonly Guid BurglaryCharge = Guid.NewGuid();
    private static readonly Guid TheftCharge = Guid.NewGuid();

    private static CaseFilingChargeDetails Burglary(int counts = 1) =>
        new(BurglaryCharge, counts, "BURGLARY OF HABITATION", "PC 30.02(c)(2)", "F2", "22990001");

    private static CaseFilingChargeDetails Theft() =>
        new(TheftCharge, 1, "THEFT PROP >=$100<$750", "PC 31.03(e)(2)", "MB", "23990010");

    private static CaseFilingDetails Details(params CaseFilingChargeDetails[] charges) =>
        new(Defendant, null, CountyAttorney, CaseFilings.InCustody, charges.Length == 0 ? [Burglary()] : charges);

    private static IReadOnlyCollection<CaseDisclosedItemRef> Report(string fingerprint = "a1") =>
        [new CaseDisclosedItemRef(CaseFilings.NarrativeItem, ReportId, fingerprint)];

    private static readonly Guid ReportId = Guid.NewGuid();

    private static (Case Case, CaseFiling Filing) FiledCase()
    {
        var c = AssignedCase();
        var filing = c.StartFiling(1, Details(), DetectiveA, Now);
        c.File(filing, CaseFilings.Portal, null, certified: true, Report(), checklistBlocks: false, DetectiveA, Now);
        c.ClearDomainEvents();
        filing.ClearDomainEvents();
        return (c, filing);
    }

    // ---- Drafts ----

    [Fact]
    public void StartFiling_CreatesDraft_WithChargesFromTheCatalog_AndLeavesTheCaseAlone()
    {
        var c = AssignedCase();

        var filing = c.StartFiling(1, Details(Burglary(counts: 2), Theft()), DetectiveA, Now);

        Assert.Equal(CaseFilings.Draft, filing.Status);
        Assert.Equal(1, filing.Number);
        Assert.Equal((c.Id, c.IncidentId, c.AgencyId), (filing.CaseId, filing.IncidentId, filing.AgencyId));
        Assert.Collection(filing.FiledCharges,
            b => Assert.Equal((BurglaryCharge, 2, "PC 30.02(c)(2)", 1), (b.ChargeId, b.Counts, b.StatuteCitation, b.Sequence)),
            t => Assert.Equal((TheftCharge, 1, 2), (t.ChargeId, t.Counts, t.Sequence)));
        Assert.Empty(filing.AcceptedCharges);
        Assert.Equal(CaseStatus.Active, c.Status);
        Assert.Empty(c.DomainEvents);
        var drafted = Assert.IsType<CaseFilingDraftedDomainEvent>(Assert.Single(filing.DomainEvents));
        Assert.Equal((filing.Id, 1, CountyAttorney), (drafted.FilingId, drafted.Number, drafted.ProsecutorOfficeId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartFiling_NeedsAnAssignedOpenCase(bool closed)
    {
        var c = closed ? AssignedCase() : OpenCase();
        if (closed)
            c.Close(CaseDispositions.Unfounded, "No offense occurred.", false, Sergeant, Now, openTaskCount: 0);

        var ex = Assert.Throws<DomainException>(() => c.StartFiling(1, Details(), Sergeant, Now));
        Assert.Equal("case.filing.not-working", ex.Code);
    }

    [Theory]
    [InlineData("case.filing.defendant")]
    [InlineData("case.filing.office")]
    [InlineData("case.filing.custody")]
    [InlineData("case.filing.charges")]
    [InlineData("case.filing.counts")]
    [InlineData("case.filing.charge-duplicate")]
    public void StartFiling_RejectsIncompleteDetails(string code)
    {
        var c = AssignedCase();
        var details = code switch
        {
            "case.filing.defendant"        => Details() with { DefendantNameId = Guid.Empty },
            "case.filing.office"           => Details() with { ProsecutorOfficeId = Guid.Empty },
            "case.filing.custody"          => Details() with { CustodyStatus = "Somewhere" },
            "case.filing.charges"          => Details() with { Charges = [] },
            "case.filing.counts"           => Details(Burglary(counts: 0)),
            _                              => Details(Burglary(), Burglary(counts: 2)),
        };

        var ex = Assert.Throws<DomainException>(() => c.StartFiling(1, details, DetectiveA, Now));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void UpdateDraft_ReplacesTheChargesAsFiled()
    {
        var c = AssignedCase();
        var filing = c.StartFiling(1, Details(Burglary()), DetectiveA, Now);

        filing.UpdateDraft(Details(Theft()) with { CustodyStatus = CaseFilings.OnBond }, DetectiveA, Now);

        Assert.Equal(TheftCharge, Assert.Single(filing.FiledCharges).ChargeId);
        Assert.Equal(CaseFilings.OnBond, filing.CustodyStatus);
    }

    [Fact]
    public void AnswerChecklist_KeepsTheLabels_AndRejectsUnknownAnswers()
    {
        var c = AssignedCase();
        var filing = c.StartFiling(1, Details(), DetectiveA, Now);

        filing.AnswerChecklist(
        [
            new("ProbableCauseAffidavit", "Probable cause affidavit", CaseFilings.ChecklistIncluded, null),
            new("LabResults", "Lab submissions and results", CaseFilings.ChecklistPending, "DNA due in March"),
            new("MediaIndex", "Media index", CaseFilings.ChecklistMissing, null),
        ], DetectiveA, Now);

        Assert.Equal(3, filing.Checklist.Count);
        Assert.Equal("DNA due in March", filing.Checklist.Single(a => a.ItemCode == "LabResults").Note);
        Assert.Equal("MediaIndex", Assert.Single(filing.UnansweredChecklistItems).ItemCode);

        var ex = Assert.Throws<DomainException>(() =>
            filing.AnswerChecklist([new("MediaIndex", "Media index", "Maybe", null)], DetectiveA, Now));
        Assert.Equal("case.filing.checklist-answer", ex.Code);
    }

    [Fact]
    public void Discard_KeepsTheDraft_AndEndsChanges()
    {
        var c = AssignedCase();
        var filing = c.StartFiling(1, Details(), DetectiveA, Now);

        filing.Discard(DetectiveA, Now);

        Assert.Equal(CaseFilings.Discarded, filing.Status);
        Assert.False(filing.IsOpen);
        Assert.Equal("case.filing.not-draft",
            Assert.Throws<DomainException>(() => filing.UpdateDraft(Details(), DetectiveA, Now)).Code);
        Assert.Equal("case.filing.discarded",
            Assert.Throws<DomainException>(() => filing.RecordExport(null, DetectiveA, Now)).Code);
    }

    // ---- Filing ----

    [Fact]
    public void File_SendsTheFirstDisclosure_AndMovesTheCaseToPendingProsecution()
    {
        var c = AssignedCase();
        var filing = c.StartFiling(1, Details(), DetectiveA, Now);
        var activityId = Guid.NewGuid();

        var disclosure = c.File(
            filing, CaseFilings.Email, "  CR-26-0412 ", certified: true,
            [
                new CaseDisclosedItemRef(CaseFilings.NarrativeItem, ReportId, "a1"),
                new CaseDisclosedItemRef(CaseFilings.ActivityItem, activityId, "b2"),
                new CaseDisclosedItemRef(CaseFilings.ActivityItem, activityId, "b2"),
            ],
            checklistBlocks: false, DetectiveA, Now);

        Assert.Equal(CaseFilings.Filed, filing.Status);
        Assert.True(filing.IsAwaitingDecision);
        Assert.Equal((Now, DetectiveA, CaseFilings.Email, "CR-26-0412"),
            (filing.FiledAtUtc, filing.FiledByUserId, filing.FilingMethod, filing.ProsecutorCaseNumber));
        Assert.Equal((1, DetectiveA, false), (disclosure.Number, disclosure.CertifiedByUserId, disclosure.IsSupplemental));
        Assert.Equal(2, filing.DisclosedItems.Count);
        Assert.Equal(CaseStatus.PendingProsecution, c.Status);
        Assert.Equal("Filed with the prosecutor.", c.StatusChanges[^1].Reason);

        var filed = Assert.IsType<CaseFiledDomainEvent>(filing.DomainEvents.Last());
        Assert.Equal((CaseFilings.InCustody, CaseFilings.Email, 1, 3), (filed.CustodyStatus, filed.Method, filed.ChargeCount, filed.ItemCount));
    }

    [Fact]
    public void File_NeedsTheCertification_AndTheReport()
    {
        var c = AssignedCase();
        var filing = c.StartFiling(1, Details(), DetectiveA, Now);

        Assert.Equal("case.filing.certify", Assert.Throws<DomainException>(() =>
            c.File(filing, CaseFilings.Portal, null, certified: false, Report(), false, DetectiveA, Now)).Code);
        Assert.Equal("case.filing.nothing", Assert.Throws<DomainException>(() =>
            c.File(filing, CaseFilings.Portal, null, certified: true, [], false, DetectiveA, Now)).Code);
        Assert.Equal("case.filing.method", Assert.Throws<DomainException>(() =>
            c.File(filing, "Pigeon", null, certified: true, Report(), false, DetectiveA, Now)).Code);

        Assert.Equal(CaseFilings.Draft, filing.Status);
        Assert.Equal(CaseStatus.Active, c.Status);
    }

    [Fact]
    public void File_WithUnansweredChecklistItems_IsBlockedOnlyInBlockMode()
    {
        var c = AssignedCase();
        var filing = c.StartFiling(1, Details(), DetectiveA, Now);
        filing.AnswerChecklist([new("MediaIndex", "Media index", CaseFilings.ChecklistMissing, null)], DetectiveA, Now);

        var ex = Assert.Throws<DomainException>(() =>
            c.File(filing, CaseFilings.Portal, null, true, Report(), checklistBlocks: true, DetectiveA, Now));
        Assert.Equal("case.filing.checklist", ex.Code);

        c.File(filing, CaseFilings.Portal, null, true, Report(), checklistBlocks: false, DetectiveA, Now);
        Assert.Equal(CaseFilings.Filed, filing.Status);
    }

    [Fact]
    public void File_FromAnotherPendingStatus_MovesToPendingProsecution_AndTwiceDoesNotRepeatTheChange()
    {
        var c = AssignedCase();
        c.ChangeStatus(CaseStatus.PendingLab, "DNA at DPS lab.", DetectiveA, Now);
        var first = c.StartFiling(1, Details(), DetectiveA, Now);
        c.File(first, CaseFilings.Portal, null, true, Report(), false, DetectiveA, Now);
        var changes = c.StatusChanges.Count;

        var second = c.StartFiling(2, Details() with { DefendantNameId = Guid.NewGuid() }, DetectiveA, Now);
        c.File(second, CaseFilings.Portal, null, true, Report(), false, DetectiveA, Now);

        Assert.Equal(CaseStatus.PendingProsecution, c.Status);
        Assert.Equal(changes, c.StatusChanges.Count);
    }

    [Fact]
    public void FiledFilings_CannotBeChanged_OnlyGivenACaseNumber()
    {
        var (_, filing) = FiledCase();

        Assert.Equal("case.filing.not-draft", Assert.Throws<DomainException>(() =>
            filing.UpdateDraft(Details(Theft()), DetectiveA, Now)).Code);
        Assert.Equal("case.filing.not-draft", Assert.Throws<DomainException>(() => filing.Discard(DetectiveA, Now)).Code);

        filing.SetProsecutorCaseNumber("CR-26-0412", DetectiveA, Now);
        Assert.Equal("CR-26-0412", filing.ProsecutorCaseNumber);
    }

    [Fact]
    public void OpenFilings_KeepTheCaseFromBeingSuspendedOrClosed()
    {
        var c = AssignedCase();

        Assert.Equal("case.open-filings", Assert.Throws<DomainException>(() =>
            c.Close(CaseDispositions.Unfounded, "No offense.", false, Sergeant, Now, openTaskCount: 0, openFilingCount: 1)).Code);
        Assert.Equal("case.open-filings", Assert.Throws<DomainException>(() =>
            c.RequestSuspension(CaseDispositions.LeadsExhausted, "Nothing left.", DetectiveA, Now, openTaskCount: 0, openFilingCount: 1)).Code);

        c.RequestClosure(CaseDispositions.Unfounded, "No offense.", false, DetectiveA, Now, openTaskCount: 0);
        Assert.Equal("case.open-filings", Assert.Throws<DomainException>(() =>
            c.ApproveClosureRequest(null, Sergeant, false, false, openTaskCount: 0, Now, openFilingCount: 1)).Code);
        Assert.Equal(CaseStatus.Active, c.Status);
    }

    // ---- The prosecutor's answer ----

    [Fact]
    public void Accepted_KeepsTheCasePending_AndKeepsTheChargesAsFiledBesideTheAccepted()
    {
        var c = AssignedCase();
        var filing = c.StartFiling(1, Details(Burglary(), Theft()), DetectiveA, Now);
        c.File(filing, CaseFilings.Portal, null, true, Report(), false, DetectiveA, Now);

        c.RecordFilingDecision(
            filing, CaseFilings.Accepted, null, "Reduced to theft.", "CR-26-0412",
            [Theft()], otherFilingsWithProsecutor: false, Sergeant, Now);

        Assert.Equal(CaseFilings.Accepted, filing.Status);
        Assert.Equal(2, filing.FiledCharges.Count());
        Assert.Equal(TheftCharge, Assert.Single(filing.AcceptedCharges).ChargeId);
        Assert.Equal(("CR-26-0412", "Reduced to theft.", Sergeant), (filing.ProsecutorCaseNumber, filing.DecisionNote, filing.DecidedByUserId));
        Assert.Equal(CaseStatus.PendingProsecution, c.Status);
        Assert.True(filing.TakesDisclosures);
        Assert.False(filing.IsOpen);
    }

    [Fact]
    public void Accepted_WithoutChargesGiven_AcceptsTheChargesAsFiled()
    {
        var (c, filing) = FiledCase();

        c.RecordFilingDecision(filing, CaseFilings.Accepted, null, null, null, null, false, Sergeant, Now);

        Assert.Equal(BurglaryCharge, Assert.Single(filing.AcceptedCharges).ChargeId);
    }

    [Fact]
    public void Accepted_WithAnEmptyChargeList_IsRefused()
    {
        var (c, filing) = FiledCase();

        var ex = Assert.Throws<DomainException>(() =>
            c.RecordFilingDecision(filing, CaseFilings.Accepted, null, null, null, [], false, Sergeant, Now));

        Assert.Equal("case.filing.accepted-charges", ex.Code);
        Assert.Equal(CaseFilings.Filed, filing.Status);
        Assert.Empty(filing.AcceptedCharges);
    }

    [Theory]
    [InlineData(CaseFilings.Returned)]
    [InlineData(CaseFilings.Declined)]
    public void ReturnedOrDeclined_PutsThePendingCaseBackToActive(string decision)
    {
        var (c, filing) = FiledCase();

        c.RecordFilingDecision(
            filing, decision, decision == CaseFilings.Declined ? CaseFilings.InsufficientEvidence : null,
            "Need the lab report and a second witness.", null, null, false, Sergeant, Now);

        Assert.Equal(decision, filing.Status);
        Assert.Equal(CaseStatus.Active, c.Status);
        var decided = Assert.IsType<CaseFilingDecidedDomainEvent>(Assert.Single(filing.DomainEvents));
        Assert.Equal(decision, decided.Decision);
        Assert.Equal(decision == CaseFilings.Declined ? CaseFilings.InsufficientEvidence : null, decided.DeclineReason);
        Assert.Equal(
            decision == CaseFilings.Declined
                ? "The prosecutor declined the filing (Insufficient evidence)."
                : "The prosecutor returned the filing for more work.",
            c.StatusChanges[^1].Reason);
    }

    [Fact]
    public void Declined_StaysPending_WhileAnotherFilingIsWithTheProsecutor()
    {
        var (c, filing) = FiledCase();

        c.RecordFilingDecision(filing, CaseFilings.Declined, CaseFilings.VictimDeclines, null, null, null,
            otherFilingsWithProsecutor: true, Sergeant, Now);

        Assert.Equal(CaseStatus.PendingProsecution, c.Status);
    }

    [Fact]
    public void Decisions_NeedTheirDetails_AndAreRecordedOnce()
    {
        var (c, filing) = FiledCase();

        Assert.Equal("case.filing.return-note", Assert.Throws<DomainException>(() =>
            c.RecordFilingDecision(filing, CaseFilings.Returned, null, " ", null, null, false, Sergeant, Now)).Code);
        Assert.Equal("case.filing.decline-reason", Assert.Throws<DomainException>(() =>
            c.RecordFilingDecision(filing, CaseFilings.Declined, "Bored", null, null, null, false, Sergeant, Now)).Code);
        Assert.Equal("case.filing.decision", Assert.Throws<DomainException>(() =>
            c.RecordFilingDecision(filing, CaseFilings.Draft, null, null, null, null, false, Sergeant, Now)).Code);

        c.RecordFilingDecision(filing, CaseFilings.Accepted, null, null, null, null, false, Sergeant, Now);
        Assert.Equal("case.filing.not-awaiting", Assert.Throws<DomainException>(() =>
            c.RecordFilingDecision(filing, CaseFilings.Declined, CaseFilings.InsufficientEvidence, null, null, null, false, Sergeant, Now)).Code);
    }

    [Fact]
    public void Refile_StartsANewDraft_OnlyFromAReturnedFiling()
    {
        var (c, filing) = FiledCase();
        Assert.Equal("case.filing.refile-status", Assert.Throws<DomainException>(() =>
            c.StartFiling(2, Details(), DetectiveA, Now, refiles: filing)).Code);

        c.RecordFilingDecision(filing, CaseFilings.Returned, null, "Get the lab report.", null, null, false, Sergeant, Now);
        var refiled = c.StartFiling(2, Details(), DetectiveA, Now, refiles: filing);

        Assert.Equal((2, filing.Id, CaseFilings.Draft), (refiled.Number, refiled.RefilesFilingId, refiled.Status));
        Assert.Equal(CaseFilings.Returned, filing.Status);
    }

    [Fact]
    public void Refile_IsRefused_WhenTheReturnedFilingIsAlreadyRefiled()
    {
        var (c, filing) = FiledCase();
        c.RecordFilingDecision(filing, CaseFilings.Returned, null, "Get the lab report.", null, null, false, Sergeant, Now);

        var ex = Assert.Throws<DomainException>(() =>
            c.StartFiling(3, Details(), DetectiveA, Now, refiles: filing, alreadyRefiled: true));

        Assert.Equal("case.filing.already-refiled", ex.Code);
    }

    // ---- Disclosure ----

    [Fact]
    public void DiscloseToProsecutor_AddsASupplementalDisclosure_AndTracksChangedContent()
    {
        var (c, filing) = FiledCase();
        var supplement = Guid.NewGuid();

        Assert.True(filing.LastDisclosureOf(CaseFilings.NarrativeItem, ReportId, "a1")!.Value.Unchanged);
        Assert.False(filing.LastDisclosureOf(CaseFilings.NarrativeItem, ReportId, "a1-edited")!.Value.Unchanged);
        Assert.Null(filing.LastDisclosureOf(CaseFilings.NarrativeItem, supplement, "c3"));

        var second = c.DiscloseToProsecutor(filing, certified: true,
            [
                new CaseDisclosedItemRef(CaseFilings.NarrativeItem, supplement, "c3"),
                new CaseDisclosedItemRef(CaseFilings.NarrativeItem, ReportId, "a1-edited"),
            ], DetectiveA, Now.AddDays(3));

        Assert.Equal((2, true, 2), (second.Number, second.IsSupplemental, second.ItemCount));
        var report = filing.LastDisclosureOf(CaseFilings.NarrativeItem, ReportId, "a1-edited")!.Value;
        Assert.Equal((2, true), (report.Disclosure.Number, report.Unchanged));
        var disclosed = Assert.IsType<CaseFilingDisclosedDomainEvent>(Assert.Single(filing.DomainEvents));
        Assert.Equal((2, 2), (disclosed.DisclosureNumber, disclosed.ItemCount));
        Assert.Equal(CaseStatus.PendingProsecution, c.Status);
    }

    [Fact]
    public void DiscloseToProsecutor_NeedsAFilingTheProsecutorHas_AndTheCertification()
    {
        var c = AssignedCase();
        var draft = c.StartFiling(1, Details(), DetectiveA, Now);

        Assert.Equal("case.filing.disclose-status", Assert.Throws<DomainException>(() =>
            c.DiscloseToProsecutor(draft, true, Report(), DetectiveA, Now)).Code);

        c.File(draft, CaseFilings.Portal, null, true, Report(), false, DetectiveA, Now);
        Assert.Equal("case.filing.certify", Assert.Throws<DomainException>(() =>
            c.DiscloseToProsecutor(draft, false, Report("a2"), DetectiveA, Now)).Code);
        Assert.Equal("case.filing.disclose-nothing", Assert.Throws<DomainException>(() =>
            c.DiscloseToProsecutor(draft, true, [], DetectiveA, Now)).Code);

        c.RecordFilingDecision(draft, CaseFilings.Declined, CaseFilings.InsufficientEvidence, null, null, null, false, Sergeant, Now);
        Assert.Equal("case.filing.disclose-status", Assert.Throws<DomainException>(() =>
            c.DiscloseToProsecutor(draft, true, Report("a2"), DetectiveA, Now)).Code);
    }

    [Fact]
    public void RecordExport_IsAuditedPerDisclosure_OrAsADraftPreview()
    {
        var c = AssignedCase();
        var filing = c.StartFiling(1, Details(), DetectiveA, Now);

        var preview = filing.RecordExport(null, DetectiveA, Now);
        Assert.Null(preview.DisclosureNumber);
        var exported = Assert.IsType<CaseFilingPacketExportedDomainEvent>(Assert.Single(preview.DomainEvents));
        Assert.Equal((filing.Id, 1, (int?)null, (int?)null), (exported.FilingId, exported.FilingNumber, exported.DisclosureNumber, exported.FileCount));
        // A draft has sent nothing, so its preview goes out without files (roadmap 1.8, D26).
        Assert.Equal("case.filing.preview-files", Assert.Throws<DomainException>(() => filing.RecordExport(null, DetectiveA, Now, 2)).Code);

        c.File(filing, CaseFilings.Portal, null, true, Report(), false, DetectiveA, Now);
        Assert.Equal("case.filing.preview-filed", Assert.Throws<DomainException>(() => filing.RecordExport(null, DetectiveA, Now)).Code);
        Assert.Equal("case.filing.no-disclosure", Assert.Throws<DomainException>(() => filing.RecordExport(2, DetectiveA, Now)).Code);
        Assert.Equal(1, filing.RecordExport(1, Sergeant, Now).DisclosureNumber);
        Assert.Equal(2, Assert.IsType<CaseFilingPacketExportedDomainEvent>(Assert.Single(filing.RecordExport(1, Sergeant, Now, 2).DomainEvents)).FileCount);

        var packet = filing.StorePacket(1, "{}", Now);
        Assert.Equal((filing.Id, c.Id, 1), (packet.FilingId, packet.CaseId, packet.DisclosureNumber));
        Assert.Throws<DomainException>(() => filing.StorePacket(2, "{}", Now));
    }

    [Fact]
    public void FilingActions_RefuseAnotherCasesFiling()
    {
        var (_, filing) = FiledCase();
        var other = AssignedCase();

        Assert.Equal("case.filing.other-case", Assert.Throws<DomainException>(() =>
            other.RecordFilingDecision(filing, CaseFilings.Accepted, null, null, null, null, false, Sergeant, Now)).Code);
        Assert.Equal("case.filing.other-case", Assert.Throws<DomainException>(() =>
            other.DiscloseToProsecutor(filing, true, Report("z"), Sergeant, Now)).Code);
    }
}
