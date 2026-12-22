using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Entities.Evidence;

/// <summary>
/// A disposition request (roadmap 1.11, D14 and D15): what each kind asks for, the items, sign-offs and decisions and the version of the terms
/// they stand for, every act refused once it is closed, and everyone who may not decide an item.
/// </summary>
public sealed class EvidenceDispositionRequestTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly EvidencePerson Custodian = new(Guid.NewGuid(), "Tech Cole", "E-7");
    private static readonly EvidencePerson Custodian2 = new(Guid.NewGuid(), "Tech Diaz", null);
    private static readonly EvidencePerson Detective = new(Guid.NewGuid(), "Det. Lane", "D-4");
    private static readonly EvidencePerson Approver = new(Guid.NewGuid(), "Lt. Price", "88");
    private static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 21);
    private static readonly EvidenceDispositionTerms Terms = new("Case is over.", DestructionMethodCode: "Incineration");
    private static readonly EvidenceProsecutorSignOff Prosecutor = new("A. Reyes", "County Attorney", new DateOnly(2026, 12, 18), "Letter 26-114");
    private static readonly EvidenceItemPeople Nobody = new(new HashSet<Guid>(), new HashSet<Guid>(), new HashSet<Guid>());
    private static readonly EvidenceDispositionVerdict Both = new([], EvidenceDispositionSignOffs.Default.ToHashSet());
    private static readonly EvidenceDispositionVerdict NoSignOffs = new([], new HashSet<EvidenceSignOffKind>());

    private readonly Guid _knife = Guid.NewGuid();
    private readonly Guid _coat = Guid.NewGuid();

    private EvidenceDispositionRequest Open(params Guid[] items) => EvidenceDispositionRequest.Open(
        Jurisdiction, Agency, EvidenceDispositionKind.Destroy, items.Length > 0 ? items : [_knife, _coat], Terms, Custodian, Now, Today);

    private static void SignAs(EvidenceDispositionRequest request, EvidencePerson officer, params Guid[] items) =>
        request.SignOffAsCaseOfficer(request.TermsVersion, items.ToDictionary(i => i, _ => false), officer, Now);

    private static void ProsecutorSigns(EvidenceDispositionRequest request, params Guid[] items) =>
        request.RecordProsecutorSignOff(request.TermsVersion, items, Prosecutor, Custodian2, Now, DateOf);

    private static void Decide(EvidenceDispositionRequest request, bool approve, EvidencePerson by, EvidenceDispositionVerdict verdict, params Guid[] items) =>
        request.Decide(request.TermsVersion, approve, items.ToDictionary(i => i, _ => (verdict, Nobody)), approve ? null : "Not yet.", by, Now);

    /// <summary>What of the two sign-offs an item still needs.</summary>
    private static IReadOnlyList<EvidenceSignOffKind> Missing(EvidenceDispositionRequest request, Guid item) => request.MissingSignOffs(item, Both);

    private static DateOnly DateOf(DateTime atUtc) => DateOnly.FromDateTime(atUtc);

    private static EvidenceDispositionItem Row(EvidenceDispositionRequest request, Guid item) =>
        request.Items.Single(i => i.EvidenceItemId == item && i.State == EvidenceDispositionItemState.Open);

    private static string Refused(Action act) => Assert.Throws<DomainException>(act).Code;

    private static EvidenceDispositionChangedDomainEvent Last(EvidenceDispositionRequest request) =>
        Assert.IsType<EvidenceDispositionChangedDomainEvent>(request.DomainEvents.Last());

    // ---- Asking ----

    [Fact]
    public void A_request_starts_with_its_items_and_the_first_version_of_its_terms_and_its_event_carries_ids_and_codes_only()
    {
        var request = Open();
        Assert.Equal((EvidenceDispositionStatus.Requested, 1, Custodian.UserId, "Tech Cole"),
            (request.Status, request.TermsVersion, request.RequestedByUserId, request.RequestedByName));
        Assert.Equal(Terms, request.Terms);
        Assert.Equal([_knife, _coat], request.OpenItemIds);
        var raised = Last(request);
        Assert.Equal((EvidenceDispositionChanges.Requested, "Destroy", 1), (raised.Change, raised.Kind, raised.TermsVersion));
        Assert.Equal([_knife, _coat], raised.EvidenceItemIds);
        Assert.DoesNotContain("Case is over", System.Text.Json.JsonSerializer.Serialize(raised), StringComparison.Ordinal);
    }

    [Fact]
    public void One_to_five_hundred_items_are_asked_for_each_once()
    {
        Assert.Equal(EvidenceDispositionRequest.ItemCode, Refused(() => EvidenceDispositionRequest.Open(
            Jurisdiction, Agency, EvidenceDispositionKind.Destroy, [], Terms, Custodian, Now, Today)));
        Assert.Equal(EvidenceDispositionRequest.ItemCode, Refused(() => Open(_knife, _knife)));
        Assert.Equal(EvidenceDispositionRequest.ItemCode, Refused(() => Open(_knife, Guid.Empty)));
        var full = Open(Enumerable.Range(0, EvidenceDispositionRequest.MaxItems).Select(_ => Guid.NewGuid()).ToArray());
        Assert.Equal(EvidenceDispositionRequest.ItemCode, Refused(() => full.AddItems(1, [_knife], Custodian, Now)));
        Assert.Throws<UnauthorizedAccessException>(() => EvidenceDispositionRequest.Open(
            Jurisdiction, Agency, EvidenceDispositionKind.Destroy, [_knife], Terms, new EvidencePerson(Guid.Empty, "", null), Now, Today));
    }

    public static TheoryData<EvidenceDispositionKind, EvidenceDispositionTerms, string?> TermsOfAKind()
    {
        var plain = new EvidenceDispositionTerms("No longer needed.");
        var order = Guid.NewGuid();
        var data = new TheoryData<EvidenceDispositionKind, EvidenceDispositionTerms, string?>();
        foreach (var kind in new[] { EvidenceDispositionKind.ReturnToOwner, EvidenceDispositionKind.Sale, EvidenceDispositionKind.ConvertToAgencyUse, EvidenceDispositionKind.WriteOff })
        {
            data.Add(kind, plain, null);
            data.Add(kind, plain with { Reason = null }, nameof(plain.Reason));
            data.Add(kind, plain with { Reason = " ok " }, nameof(plain.Reason));
            data.Add(kind, plain with { Reason = new string('x', EvidenceDispositionTerms.ReasonMaxLength + 1) }, nameof(plain.Reason));
            data.Add(kind, plain with { PartyCode = "Court" }, nameof(plain.PartyCode));
            data.Add(kind, plain with { PartyReference = "L-1" }, nameof(plain.PartyReference));
            data.Add(kind, plain with { DestructionMethodCode = "Shredding" }, nameof(plain.DestructionMethodCode));
            data.Add(kind, plain with { ReviewOn = Today.AddDays(9) }, nameof(plain.ReviewOn));
        }
        data.Add(EvidenceDispositionKind.Destroy, plain, nameof(plain.DestructionMethodCode));
        data.Add(EvidenceDispositionKind.Destroy, Terms with { CourtOrderId = order, OrderDirectsDisposition = true }, null);
        data.Add(EvidenceDispositionKind.Destroy, Terms with { OrderDirectsDisposition = true }, nameof(plain.OrderDirectsDisposition));
        data.Add(EvidenceDispositionKind.Sale, plain with { CourtOrderId = order }, null);
        data.Add(EvidenceDispositionKind.Sale, plain with { CourtOrderId = order, OrderDirectsDisposition = true }, nameof(plain.OrderDirectsDisposition));
        data.Add(EvidenceDispositionKind.WriteOff, plain with { CourtOrderId = order }, nameof(plain.CourtOrderId));
        foreach (var kind in new[] { EvidenceDispositionKind.TransferPermanently, EvidenceDispositionKind.DeliverForDisposition })
        {
            data.Add(kind, plain, nameof(plain.PartyCode));
            data.Add(kind, plain with { PartyCode = "Court" }, null);
        }
        var kept = plain with { PartyCode = "CrimeLaboratory", PartyReference = "L-26-7" };
        data.Add(EvidenceDispositionKind.KeptByParty, kept, null);
        data.Add(EvidenceDispositionKind.KeptByParty, kept with { PartyCode = " Court " }, null);
        data.Add(EvidenceDispositionKind.KeptByParty, kept with { PartyCode = "OtherAgency" }, nameof(plain.PartyCode));
        data.Add(EvidenceDispositionKind.KeptByParty, kept with { PartyReference = " " }, nameof(plain.PartyReference));
        data.Add(EvidenceDispositionKind.KeptByParty, kept with { PartyReference = new string('9', 51) }, nameof(plain.PartyReference));
        data.Add(EvidenceDispositionKind.KeptByParty, kept with { CourtOrderId = order }, nameof(plain.CourtOrderId));
        data.Add(EvidenceDispositionKind.Retain, plain, nameof(plain.ReviewOn));
        data.Add(EvidenceDispositionKind.Retain, plain with { ReviewOn = Today }, nameof(plain.ReviewOn));
        data.Add(EvidenceDispositionKind.Retain, plain with { ReviewOn = Today.AddDays(1) }, null);
        data.Add(EvidenceDispositionKind.Retain, plain with { ReviewOn = Today.AddYears(EvidenceDispositionTerms.MaxYearsToReview) }, null);
        data.Add(EvidenceDispositionKind.Retain, plain with { ReviewOn = Today.AddYears(EvidenceDispositionTerms.MaxYearsToReview).AddDays(1) }, nameof(plain.ReviewOn));
        data.Add(EvidenceDispositionKind.Retain, plain with { ReviewOn = Today.AddDays(1), CourtOrderId = order }, nameof(plain.CourtOrderId));
        return data;
    }

    [Theory]
    [MemberData(nameof(TermsOfAKind))]
    public void Each_kind_asks_for_its_own_terms_and_takes_no_others(EvidenceDispositionKind kind, EvidenceDispositionTerms terms, string? wrong)
    {
        Assert.Equal(wrong, terms.ProblemFor(kind, Today)?.Term);
        var asking = () => EvidenceDispositionRequest.Open(Jurisdiction, Agency, kind, [_knife], terms, Custodian, Now, Today);
        if (wrong is null)
            asking();
        else
            Assert.Equal(EvidenceDispositionRequest.TermsCode, Refused(() => asking()));
    }

    // ---- What a change does ----

    [Fact]
    public void Changed_terms_set_every_sign_off_and_approval_aside_and_the_same_terms_again_change_nothing()
    {
        var request = Open();
        SignAs(request, Detective, _knife, _coat);
        ProsecutorSigns(request, _knife, _coat);
        Decide(request, approve: true, Approver, Both, _knife, _coat);
        Assert.Equal(EvidenceDispositionStatus.Approved, request.Status);

        Assert.False(request.ChangeTerms(1, Terms with { Reason = "  Case is over. ", PartyCode = " " }, Custodian, Now, Today));
        Assert.Equal((EvidenceDispositionStatus.Approved, 1), (request.Status, request.TermsVersion));

        Assert.True(request.ChangeTerms(1, Terms with { DestructionMethodCode = "Smelting" }, Custodian, Now, Today));
        Assert.Equal((EvidenceDispositionStatus.Requested, 2, "Smelting"), (request.Status, request.TermsVersion, request.Terms.DestructionMethodCode));
        Assert.Equal(EvidenceDispositionSignOffs.Default, Missing(request, _knife));
        Assert.Null(request.StandingDecision(_knife));
        // What was signed and decided stays on file, on the version it was about.
        Assert.Equal((4, 2, 2), (request.SignOffs.Count, request.Decisions.Count, request.TermsVersions.Count));
        Assert.Equal(Terms, request.TermsVersions.Single(t => t.Version == 1).Terms);

        // It is signed again, on the new terms.
        SignAs(request, Detective, _knife);
        Assert.Equal([EvidenceSignOffKind.Prosecutor], Missing(request, _knife));
    }

    [Fact]
    public void What_happens_to_an_item_sets_its_sign_offs_and_approval_aside_and_both_are_given_again()
    {
        var request = Open();
        SignAs(request, Detective, _knife, _coat);
        ProsecutorSigns(request, _knife, _coat);
        Decide(request, approve: true, Approver, Both, _knife, _coat);
        request.SetAside(Row(request, _knife), Now.AddHours(1));

        // Of the item it happened to, and of no other.
        Assert.Equal(EvidenceDispositionStatus.Requested, request.Status);
        Assert.Null(request.StandingDecision(_knife));
        Assert.Equal(EvidenceDispositionSignOffs.Default, Missing(request, _knife));
        Assert.Empty(Missing(request, _coat));
        Assert.NotNull(request.StandingDecision(_coat));
        Assert.Equal(EvidenceDispositionCodes.SignOffRequired, Refused(() => Decide(request, approve: true, Approver, Both, _knife)));

        var later = Now.AddHours(2);
        request.SignOffAsCaseOfficer(1, new Dictionary<Guid, bool> { [_knife] = false }, Detective, later);
        request.RecordProsecutorSignOff(1, [_knife], Prosecutor with { SignedOn = Today }, Custodian2, later, DateOf);
        Assert.Equal(EvidenceDispositionRequest.SignedOffCode,
            Refused(() => request.SignOffAsCaseOfficer(1, new Dictionary<Guid, bool> { [_knife] = false }, Detective, later)));
        request.Decide(1, true, new Dictionary<Guid, (EvidenceDispositionVerdict, EvidenceItemPeople)> { [_knife] = (Both, Nobody) }, null, Approver, later);
        Assert.Equal((EvidenceDispositionStatus.Approved, 3, 6), (request.Status, request.Decisions.Count, request.SignOffs.Count));

        request.RemoveItems([_coat], Custodian, later);
        Assert.Throws<InvalidOperationException>(() => request.SetAside(request.Items.Single(i => i.EvidenceItemId == _coat), later));
        Assert.Throws<ArgumentException>(() => Open().SetAside(Row(request, _knife), later));
    }

    [Fact]
    public void A_prosecutors_document_older_than_what_set_the_sign_offs_aside_is_not_recorded_for_the_item()
    {
        var request = Open();
        ProsecutorSigns(request, _knife, _coat);
        // 03:00 UTC is still the day before at the agency.
        static DateOnly Central(DateTime atUtc) => DateOnly.FromDateTime(atUtc.AddHours(-6));
        var setAside = new DateTime(2026, 12, 23, 3, 0, 0, DateTimeKind.Utc);
        request.SetAside(Row(request, _knife), setAside);

        void Record(EvidenceProsecutorSignOff prosecutor) => request.RecordProsecutorSignOff(1, [_knife], prosecutor, Custodian2, setAside.AddDays(1), Central);
        Assert.Equal(EvidenceDispositionCodes.OldDocument, Refused(() => Record(Prosecutor)));
        Assert.Equal(EvidenceDispositionCodes.OldDocument, Refused(() => Record(Prosecutor with { SignedOn = new DateOnly(2026, 12, 21) })));
        Assert.False(request.IsOldDocument(_coat, Prosecutor, Central));
        Record(Prosecutor with { SignedOn = new DateOnly(2026, 12, 22) });
        Assert.Equal([EvidenceSignOffKind.CaseOfficer], Missing(request, _knife));
    }

    [Fact]
    public void Whoever_approved_an_item_signs_nothing_off_on_it_until_the_approval_is_set_aside()
    {
        var request = Open();
        Decide(request, approve: true, Approver, NoSignOffs, _knife);
        Assert.Equal(EvidenceDispositionCodes.SeparationOfDuties, Refused(() => SignAs(request, Approver, _knife)));
        Assert.Equal(EvidenceDispositionCodes.SeparationOfDuties, Refused(() => request.RecordProsecutorSignOff(1, [_knife], Prosecutor, Approver, Now, DateOf)));
        Assert.True(request.HasApproved(_knife, Approver.UserId));
        SignAs(request, Approver, _coat);

        request.SetAside(Row(request, _knife), Now);
        request.SignOffAsCaseOfficer(1, new Dictionary<Guid, bool> { [_knife] = false }, Approver, Now.AddHours(1));
        // And so they do not approve it again.
        Assert.Equal(EvidenceDispositionCodes.SeparationOfDuties, Refused(() => Decide(request, approve: true, Approver, NoSignOffs, _knife)));
    }

    [Fact]
    public void An_approver_who_then_handles_the_item_no_longer_counts_and_someone_else_decides_it()
    {
        var request = Open(_knife);
        Decide(request, approve: true, Approver, NoSignOffs, _knife);
        Assert.True(request.IsApproved(_knife, Nobody));
        Assert.Contains(EvidenceDispositionRequest.DecidedCode, request.DecisionProblems(_knife, true, Detective, NoSignOffs, Nobody).Select(p => p.Code));

        var moved = Nobody with { HandledBy = new HashSet<Guid> { Approver.UserId } };
        Assert.False(request.IsApproved(_knife, moved));
        request.Decide(1, true, new Dictionary<Guid, (EvidenceDispositionVerdict, EvidenceItemPeople)> { [_knife] = (NoSignOffs, moved) }, null, Detective, Now.AddHours(1));
        Assert.Equal(Detective.UserId, request.StandingDecision(_knife)?.DecidedByUserId);
        Assert.True(request.IsApproved(_knife, moved));
    }

    [Fact]
    public void An_act_on_terms_that_were_replaced_since_is_refused()
    {
        var request = Open();
        request.ChangeTerms(1, Terms with { DestructionMethodCode = "Smelting" }, Custodian, Now, Today);
        foreach (var act in new Action[]
                 {
                     () => request.ChangeTerms(1, Terms, Custodian, Now, Today),
                     () => request.AddItems(1, [Guid.NewGuid()], Custodian, Now),
                     () => request.SignOffAsCaseOfficer(1, new Dictionary<Guid, bool> { [_knife] = false }, Detective, Now),
                     () => request.RecordProsecutorSignOff(1, [_knife], Prosecutor, Custodian2, Now, DateOf),
                     () => request.Decide(1, true, new Dictionary<Guid, (EvidenceDispositionVerdict, EvidenceItemPeople)> { [_knife] = (NoSignOffs, Nobody) }, null, Approver, Now),
                     () => request.Decide(1, false, new Dictionary<Guid, (EvidenceDispositionVerdict, EvidenceItemPeople)> { [_knife] = (NoSignOffs, Nobody) }, "Not yet.", Approver, Now),
                 })
            Assert.Equal(EvidenceDispositionCodes.TermsChanged, Refused(act));
    }

    [Fact]
    public void Items_are_added_only_while_nobody_ever_signed_off_or_decided()
    {
        var request = Open(_knife);
        request.AddItems(1, [_coat], Custodian2, Now);
        Assert.Equal((EvidenceDispositionChanges.ItemsAdded, _coat), (Last(request).Change, Assert.Single(Last(request).EvidenceItemIds)));
        Assert.Equal(EvidenceDispositionRequest.ItemCode, Refused(() => request.AddItems(1, [_coat], Custodian, Now)));

        SignAs(request, Detective, _knife);
        Assert.Equal(EvidenceDispositionRequest.ItemsFixedCode, Refused(() => request.AddItems(1, [Guid.NewGuid()], Custodian, Now)));
        // Set aside since or not.
        request.ChangeTerms(1, Terms with { DestructionMethodCode = "Smelting" }, Custodian, Now, Today);
        Assert.Equal(EvidenceDispositionRequest.ItemsFixedCode, Refused(() => request.AddItems(2, [Guid.NewGuid()], Custodian, Now)));

        var denied = Open();
        Decide(denied, approve: false, Approver, Both, _knife);
        Assert.Equal(EvidenceDispositionRequest.ItemsFixedCode, Refused(() => denied.AddItems(1, [_knife], Custodian, Now)));
    }

    [Fact]
    public void Items_come_off_at_any_step_but_not_the_last_and_what_is_left_says_how_the_request_stands()
    {
        var request = Open();
        Decide(request, approve: true, Approver, NoSignOffs, _knife);
        Assert.Equal(EvidenceDispositionStatus.Requested, request.Status);
        request.RemoveItems([_coat], Custodian2, Now);
        Assert.Equal(EvidenceDispositionStatus.Approved, request.Status);
        var off = request.Items.Single(i => i.EvidenceItemId == _coat);
        Assert.Equal((EvidenceDispositionItemState.Removed, (DateTime?)Now, "Tech Diaz"), (off.State, off.EndedAtUtc, off.EndedByName));
        Assert.Equal(EvidenceDispositionRequest.ItemCode, Refused(() => request.RemoveItems([_coat], Custodian, Now)));
        Assert.Contains("Cancel it instead", Assert.Throws<DomainException>(() => request.RemoveItems([_knife], Custodian, Now)).Message);
    }

    // ---- Sign-offs ----

    [Fact]
    public void Each_sign_off_is_given_once_for_an_item_and_says_who_and_for_whom()
    {
        var request = Open();
        request.SignOffAsCaseOfficer(1, new Dictionary<Guid, bool> { [_knife] = false, [_coat] = true }, Detective, Now);
        Assert.Equal(EvidenceDispositionRequest.SignedOffCode, Refused(() => SignAs(request, Detective, _knife)));
        Assert.Equal([(_knife, false), (_coat, true)], request.SignOffs.Select(s => (s.EvidenceItemId, s.ForOfficerWhoLeft)));
        // Told apart in the trail: nobody's case officer signed the coat off.
        Assert.Equal([(EvidenceDispositionChanges.CaseOfficerSignedOff, _knife), (EvidenceDispositionChanges.SupervisorSignedOff, _coat)],
            request.DomainEvents.OfType<EvidenceDispositionChangedDomainEvent>().Skip(1).Select(e => (e.Change, e.EvidenceItemIds.Single())));
        ProsecutorSigns(request, _knife);
        var recorded = request.SignOffs.Last();
        Assert.Equal((EvidenceSignOffKind.Prosecutor, "A. Reyes", "County Attorney", "Letter 26-114", Custodian2.UserId, 1),
            (recorded.Kind, recorded.ProsecutorName, recorded.ProsecutorOffice, recorded.DocumentReference, recorded.RecordedByUserId, recorded.TermsVersion));
        Assert.DoesNotContain("Reyes", System.Text.Json.JsonSerializer.Serialize(Last(request)), StringComparison.Ordinal);
        Assert.Equal(EvidenceDispositionRequest.ItemCode, Refused(() => SignAs(request, Detective, Guid.NewGuid())));
    }

    [Fact]
    public void Whoever_asked_for_an_item_does_not_record_the_prosecutors_sign_off_on_it()
    {
        // Opened by one, terms once by another, the coat put on by a third.
        var adder = new EvidencePerson(Guid.NewGuid(), "Tech Moss", null);
        var other = new EvidencePerson(Guid.NewGuid(), "Tech Vance", null);
        var request = Open(_knife);
        request.AddItems(1, [_coat], adder, Now);
        request.ChangeTerms(1, Terms with { DestructionMethodCode = "Smelting" }, other, Now, Today);
        request.ChangeTerms(2, Terms, Custodian, Now, Today);
        foreach (var by in new[] { Custodian, other })
            Assert.Equal(EvidenceDispositionCodes.SeparationOfDuties, Refused(() => request.RecordProsecutorSignOff(3, [_knife], Prosecutor, by, Now, DateOf)));
        Assert.Equal(EvidenceDispositionCodes.SeparationOfDuties, Refused(() => request.RecordProsecutorSignOff(3, [_coat], Prosecutor, adder, Now, DateOf)));
        request.RecordProsecutorSignOff(3, [_knife], Prosecutor, adder, Now, DateOf); // asked for the coat, not the knife
        request.RecordProsecutorSignOff(3, [_coat], Prosecutor, Custodian2, Now, DateOf);
    }

    [Fact]
    public void The_prosecutors_document_is_named_in_full_and_not_from_the_future()
    {
        var request = Open();
        foreach (var wrong in new[]
                 {
                     Prosecutor with { ProsecutorName = " " }, Prosecutor with { ProsecutorOffice = null }, Prosecutor with { DocumentReference = "" },
                     Prosecutor with { DocumentReference = new string('a', EvidenceProsecutorSignOff.DocumentReferenceMaxLength + 1) },
                     Prosecutor with { SignedOn = null }, Prosecutor with { SignedOn = Today.AddDays(1) }, Prosecutor with { SignedOn = new DateOnly(1026, 1, 1) },
                 })
            Assert.Throws<DomainException>(() => request.RecordProsecutorSignOff(1, [_knife], wrong, Custodian2, Now, DateOf));
        Assert.Empty(request.SignOffs);
    }

    // ---- Decisions ----

    [Fact]
    public void An_item_is_approved_only_with_every_sign_off_on_the_terms_in_force()
    {
        var request = Open();
        Assert.Equal(EvidenceDispositionCodes.SignOffRequired, Refused(() => Decide(request, approve: true, Approver, Both, _knife)));
        SignAs(request, Detective, _knife);
        var missing = Assert.Throws<DomainException>(() => Decide(request, approve: true, Approver, Both, _knife));
        Assert.Equal("The item still needs the prosecutor's sign-off.", missing.Message);
        ProsecutorSigns(request, _knife);
        Decide(request, approve: true, Approver, Both, _knife);
        Assert.Equal(EvidenceDispositionRequest.DecidedCode, Refused(() => Decide(request, approve: true, Approver, Both, _knife)));
        // One approved is not denied afterwards: the request is cancelled, or the item taken off.
        Assert.Equal(EvidenceDispositionRequest.DecidedCode, Refused(() => Decide(request, approve: false, Approver, Both, _knife)));

        // All or nothing, by hand too: the coat has no sign-off.
        Assert.Equal(EvidenceDispositionCodes.SignOffRequired, Refused(() => Decide(request, approve: true, Approver, Both, _coat)));
        Assert.Equal(EvidenceDispositionStatus.Requested, request.Status);
    }

    [Fact]
    public void An_approval_is_refused_by_any_rule_and_a_denial_by_none_but_who_makes_it()
    {
        var held = new EvidenceDispositionVerdict([new(EvidenceDispositionCodes.OnHold, "The item is on hold.")], Both.SignOffs);
        var request = Open();
        Assert.Equal([EvidenceDispositionCodes.OnHold, EvidenceDispositionCodes.SignOffRequired],
            request.DecisionProblems(_knife, approve: true, Approver, held, Nobody).Select(p => p.Code));
        Assert.Empty(request.DecisionProblems(_knife, approve: false, Approver, held, Nobody));

        Decide(request, approve: false, Approver, held, _knife);
        var denied = request.Items.Single(i => i.EvidenceItemId == _knife);
        Assert.Equal((EvidenceDispositionItemState.Denied, EvidenceDispositionStatus.Requested), (denied.State, request.Status));
        Assert.Equal("Not yet.", request.Decisions.Single().Note);
        Decide(request, approve: false, Approver, held, _coat);
        Assert.Equal(EvidenceDispositionStatus.Denied, request.Status);
        Assert.Equal(EvidenceDispositionChanges.Denied, Last(request).Change);
    }

    [Fact]
    public void A_denial_says_why()
    {
        var request = Open();
        foreach (var note in new[] { null, " ", "no" })
            Assert.Throws<DomainException>(() => request.Decide(1, false,
                new Dictionary<Guid, (EvidenceDispositionVerdict, EvidenceItemPeople)> { [_knife] = (NoSignOffs, Nobody) }, note, Approver, Now));
        Assert.Empty(request.Decisions);
    }

    /// <summary>The separation matrix (D15): each part someone can have in an item, and that it bars them from approving it and from denying it.</summary>
    [Fact]
    public void Nobody_who_had_a_part_in_an_item_decides_it_either_way()
    {
        var opener = Custodian;
        var changer = new EvidencePerson(Guid.NewGuid(), "Tech Vance", null);
        var adder = new EvidencePerson(Guid.NewGuid(), "Tech Moss", null);
        var signedAnotherRequest = new EvidencePerson(Guid.NewGuid(), "Det. Ruiz", null);
        var handler = new EvidencePerson(Guid.NewGuid(), "Officer Ortiz", null);
        var releaser = new EvidencePerson(Guid.NewGuid(), "Sgt. Boyd", null);
        var request = Open(_knife);
        request.AddItems(1, [_coat], adder, Now);
        // The changer's terms were replaced again, and the detective's sign-off set aside with them: both still count.
        request.ChangeTerms(1, Terms with { DestructionMethodCode = "Smelting" }, changer, Now, Today);
        SignAs(request, Detective, _coat);
        request.ChangeTerms(2, Terms, opener, Now, Today);
        ProsecutorSigns(request, _coat);
        var people = new EvidenceItemPeople(new HashSet<Guid> { handler.UserId }, new HashSet<Guid> { signedAnotherRequest.UserId }, new HashSet<Guid> { releaser.UserId });

        foreach (var (person, rule) in new[]
                 {
                     (opener, EvidenceSeparationRule.AskedForIt), (changer, EvidenceSeparationRule.AskedForIt), (adder, EvidenceSeparationRule.AskedForIt),
                     (handler, EvidenceSeparationRule.HandledIt), (Detective, EvidenceSeparationRule.SignedItOff), (Custodian2, EvidenceSeparationRule.SignedItOff),
                     (signedAnotherRequest, EvidenceSeparationRule.SignedItOff), (releaser, EvidenceSeparationRule.ReleasedAHold),
                 })
        {
            Assert.Equal(rule, request.WhyNotDecider(_coat, person.UserId, people));
            foreach (var approve in new[] { true, false })
                Assert.Equal([EvidenceSeparation.Refusal(rule)], request.DecisionProblems(_coat, approve, person, NoSignOffs, people));
        }
        Assert.Null(request.WhyNotDecider(_coat, Approver.UserId, people));

        // A part in one item is no part in another: the adder and the signers may decide the knife, and the opener may not.
        foreach (var person in new[] { adder, Detective, Custodian2 })
            Assert.Null(request.WhyNotDecider(_knife, person.UserId, Nobody));
        Assert.NotNull(request.WhyNotDecider(_knife, opener.UserId, Nobody));
        Assert.NotNull(request.WhyNotDecider(_knife, changer.UserId, Nobody));
    }

    // ---- Closed ----

    [Fact]
    public void A_cancelled_request_keeps_its_reason_frees_its_items_and_takes_nothing_more()
    {
        var request = Open();
        Assert.Equal(EvidenceDispositionRequest.NoteCode, Refused(() => request.Cancel(" ", Custodian, Now)));
        request.Cancel("Asked for by mistake.", Custodian2, Now);
        Assert.Equal((EvidenceDispositionStatus.Cancelled, "Asked for by mistake.", (Guid?)Custodian2.UserId), (request.Status, request.CancelReason, request.CancelledByUserId));
        Assert.All(request.Items, i => Assert.Equal(EvidenceDispositionItemState.Cancelled, i.State));
        Assert.Equal([_knife, _coat], Last(request).EvidenceItemIds);
        AssertTakesNothing(request);
    }

    [Fact]
    public void A_request_denied_in_full_takes_nothing_more()
    {
        var request = Open();
        Decide(request, approve: false, Approver, Both, _knife, _coat);
        AssertTakesNothing(request);
    }

    private void AssertTakesNothing(EvidenceDispositionRequest request)
    {
        var events = request.DomainEvents.Count;
        foreach (var act in new Action[]
                 {
                     () => request.ChangeTerms(1, Terms with { DestructionMethodCode = "Smelting" }, Custodian, Now, Today),
                     () => request.AddItems(1, [Guid.NewGuid()], Custodian, Now),
                     () => request.RemoveItems([_knife], Custodian, Now),
                     () => SignAs(request, Detective, _knife),
                     () => ProsecutorSigns(request, _knife),
                     () => Decide(request, approve: true, Approver, NoSignOffs, _knife),
                     () => request.Cancel("Asked for by mistake.", Custodian, Now),
                 })
            Assert.Equal(EvidenceDispositionRequest.ClosedCode, Refused(act));
        Assert.Equal(events, request.DomainEvents.Count);
    }
}
