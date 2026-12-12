using FluentValidation;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Tests.Evidence;

/// <summary>
/// The evidence item requests' field rules (roadmap 1.11 PR 3b) answer a client that is not behind a form before any handler
/// runs: lengths, quantity, amount and weight bounds and scales, the batch's 1 to 200 items, the fields each act takes and
/// nothing it does not, pre-printed tag shapes, and the reason a late entry needs. Where the aggregate checks the same value, it
/// refuses it too.
/// </summary>
public sealed class EvidenceItemValidationTests
{
    // A fixed time long before any test runs: a late entry whatever the clock says.
    private static readonly DateTime LongAgo = new(2026, 1, 5, 14, 0, 0, DateTimeKind.Utc);

    private static TakeEvidenceInCommand Intake() => new(
        InvolvementOwnerTypes.Incident, Guid.NewGuid(), Guid.NewGuid(), EvidenceCustodyReason.Evidence, "GeneralEvidence",
        new EvidenceValuesInput(1, "BAG", "S-100"), DropOffLocationId: Guid.NewGuid());

    private static RecordCustodyEventsCommand Batch(EvidenceCustodyKind kind, int items = 1) =>
        new(kind, ItemIds: Enumerable.Range(0, items).Select(_ => Guid.NewGuid()).ToList());

    private static void AssertRefused<T>(AbstractValidator<T> validator, T request, string property)
    {
        var result = validator.Validate(request);
        Assert.False(result.IsValid, $"{property} was let through.");
        Assert.True(result.Errors.Any(e => e.PropertyName == property),
            $"Expected an error on {property}, got: {string.Join("; ", result.Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}"))}");
    }

    private static void AssertValid<T>(AbstractValidator<T> validator, T request)
    {
        var result = validator.Validate(request);
        Assert.True(result.IsValid, string.Join("; ", result.Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}")));
    }

    // ---- Intake ----

    [Fact]
    public void A_valid_intake_passes() => AssertValid(new TakeEvidenceInValidator(), Intake());

    [Theory]
    [InlineData(0)]
    [InlineData(1_000_000)]
    public void The_quantity_is_1_to_999999_and_the_aggregate_agrees(int quantity)
    {
        AssertRefused(new TakeEvidenceInValidator(), Intake() with { Values = new EvidenceValuesInput(quantity) }, "Values.Quantity");
        Assert.Throws<Modules.Records.Domain.Common.Exceptions.DomainException>(() =>
            EvidencePackage.Checked(new EvidenceValuesInput(quantity).ToPackage(), EvidenceRetentionClasses.General));
    }

    [Fact]
    public void A_seal_number_over_30_and_a_category_over_100_characters_are_refused()
    {
        AssertRefused(new TakeEvidenceInValidator(), Intake() with { Values = new EvidenceValuesInput(1, SealNumber: new string('S', 31)) },
            "Values.SealNumber");
        AssertRefused(new TakeEvidenceInValidator(), Intake() with { CategoryCode = new string('C', 101) }, nameof(TakeEvidenceInCommand.CategoryCode));
        AssertRefused(new TakeEvidenceInValidator(), Intake() with { CategoryCode = "" }, nameof(TakeEvidenceInCommand.CategoryCode));
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("100000000")]
    [InlineData("12.345")]
    public void A_counted_amount_is_0_to_99999999_99_in_cents(string amount) =>
        AssertRefused(new TakeEvidenceInValidator(), Intake() with { Values = new EvidenceValuesInput(1, CurrencyAmount: decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)) },
            "Values.CurrencyAmount");

    [Fact]
    public void An_amount_with_a_trailing_zero_past_the_cents_is_the_same_amount() =>
        AssertValid(new TakeEvidenceInValidator(), Intake() with { Values = new EvidenceValuesInput(1, CurrencyAmount: 12.500m) });

    [Fact]
    public void A_weight_is_over_0_to_a_thousandth_with_its_unit_and_a_unit_needs_a_weight()
    {
        var validator = new TakeEvidenceInValidator();
        AssertRefused(validator, Intake() with { Values = new EvidenceValuesInput(1, GrossWeight: 0m, WeightUnit: "g") }, "Values.GrossWeight");
        AssertRefused(validator, Intake() with { Values = new EvidenceValuesInput(1, GrossWeight: 1.0001m, WeightUnit: "g") }, "Values.GrossWeight");
        AssertRefused(validator, Intake() with { Values = new EvidenceValuesInput(1, GrossWeight: 2m) }, "Values.WeightUnit");
        AssertRefused(validator, Intake() with { Values = new EvidenceValuesInput(1, GrossWeight: 2m, WeightUnit: "stone") }, "Values.WeightUnit");
        AssertRefused(validator, Intake() with { Values = new EvidenceValuesInput(1, WeightUnit: "g") }, "Values.WeightUnit");
        AssertValid(validator, Intake() with { Values = new EvidenceValuesInput(1, GrossWeight: 2.125m, WeightUnit: "KG") });
    }

    [Theory]
    [InlineData("AB1")]
    [InlineData("EV 2026 1")]
    [InlineData("LOC:SHELF-1")]
    [InlineData("A1234567890123456789012345678901")]
    public void A_pre_printed_tag_is_4_to_30_letters_digits_and_dashes(string tag) =>
        AssertRefused(new TakeEvidenceInValidator(), Intake() with { PrePrintedTag = tag }, nameof(TakeEvidenceInCommand.PrePrintedTag));

    [Fact]
    public void A_pre_printed_tag_in_lower_case_passes() =>
        AssertValid(new TakeEvidenceInValidator(), Intake() with { PrePrintedTag = " bag-0042 " });

    [Fact]
    public void An_intake_goes_into_a_drop_locker_or_to_a_custodian_one_of_them()
    {
        var validator = new TakeEvidenceInValidator();
        AssertRefused(validator, Intake() with { DropOffLocationId = null }, nameof(TakeEvidenceInCommand.DropOffLocationId));
        AssertRefused(validator, Intake() with { CustodianUserId = Guid.NewGuid() }, nameof(TakeEvidenceInCommand.DropOffLocationId));
        AssertValid(validator, Intake() with { DropOffLocationId = null, CustodianUserId = Guid.NewGuid() });
    }

    [Fact]
    public void Only_an_incident_arrest_or_citation_takes_an_item_in() =>
        AssertRefused(new TakeEvidenceInValidator(), Intake() with { OwnerType = "Case" }, nameof(TakeEvidenceInCommand.OwnerType));

    [Fact]
    public void A_late_entry_needs_a_reason_of_at_most_500_characters()
    {
        var validator = new TakeEvidenceInValidator();
        AssertRefused(validator, Intake() with { OccurredAtUtc = LongAgo }, nameof(TakeEvidenceInCommand.Reason));
        AssertRefused(validator, Intake() with { OccurredAtUtc = LongAgo, Reason = new string('r', 501) }, nameof(TakeEvidenceInCommand.Reason));
        AssertValid(validator, Intake() with { OccurredAtUtc = LongAgo, Reason = "Paper form entered after the shift" });
        AssertValid(validator, Intake() with { OccurredAtUtc = null });
    }

    [Fact]
    public void An_act_cannot_have_happened_in_the_future()
    {
        var future = new DateTime(2099, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        AssertRefused(new TakeEvidenceInValidator(), Intake() with { OccurredAtUtc = future }, "OccurredAtUtc");
        AssertRefused(new RecordCustodyEventsValidator(), Batch(EvidenceCustodyKind.Moved) with { LocationId = Guid.NewGuid(), OccurredAtUtc = future },
            "OccurredAtUtc");
    }

    [Fact]
    public void Notes_are_at_most_2000_characters() =>
        AssertRefused(new TakeEvidenceInValidator(), Intake() with { Notes = new string('n', EvidenceItem.NotesMaxLength + 1) },
            nameof(TakeEvidenceInCommand.Notes));

    // ---- The batch ----

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void A_batch_names_1_to_200_items(int count) =>
        AssertRefused(new RecordCustodyEventsValidator(), Batch(EvidenceCustodyKind.Moved, count) with { LocationId = Guid.NewGuid() },
            nameof(RecordCustodyEventsCommand.ItemIds));

    [Fact]
    public void A_batch_of_200_items_by_id_and_tag_passes()
    {
        var command = Batch(EvidenceCustodyKind.Moved, 150) with
        {
            LocationId = Guid.NewGuid(),
            Tags = Enumerable.Range(1, 50).Select(n => $"EV-2026-{n:D6}").ToList(),
        };
        AssertValid(new RecordCustodyEventsValidator(), command);
        AssertRefused(new RecordCustodyEventsValidator(), command with { Tags = [.. command.Tags!, "EV-2026-000051"] },
            nameof(RecordCustodyEventsCommand.ItemIds));
    }

    [Fact]
    public void A_tag_in_a_batch_has_a_tags_shape() =>
        AssertRefused(new RecordCustodyEventsValidator(), new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved, Tags: ["LOC:MAIN"], LocationId: Guid.NewGuid()),
            "Tags[0]");

    [Theory]
    [InlineData(EvidenceCustodyKind.Submitted)]
    [InlineData(EvidenceCustodyKind.WitnessConfirmed)]
    [InlineData(EvidenceCustodyKind.Received)]
    [InlineData(EvidenceCustodyKind.ReclassifyRequested)]
    [InlineData(EvidenceCustodyKind.ReclassifyConfirmed)]
    [InlineData(EvidenceCustodyKind.ReclassifyRefused)]
    [InlineData(EvidenceCustodyKind.Corrected)]
    public void An_act_with_a_request_of_its_own_is_not_recorded_in_a_batch(EvidenceCustodyKind kind) =>
        AssertRefused(new RecordCustodyEventsValidator(), Batch(kind), nameof(RecordCustodyEventsCommand.Kind));

    [Fact]
    public void A_field_the_act_does_not_take_is_refused_not_dropped()
    {
        var validator = new RecordCustodyEventsValidator();
        AssertRefused(validator, Batch(EvidenceCustodyKind.Moved) with { LocationId = Guid.NewGuid(), DueOn = new DateOnly(2026, 12, 30) },
            nameof(RecordCustodyEventsCommand.DueOn));
        AssertRefused(validator, Batch(EvidenceCustodyKind.Withdrawn) with { UserId = Guid.NewGuid() }, nameof(RecordCustodyEventsCommand.UserId));
        AssertRefused(validator, Batch(EvidenceCustodyKind.ReturnedFromParty) with { SealIntact = true }, nameof(RecordCustodyEventsCommand.SealIntact));
        AssertRefused(validator, Batch(EvidenceCustodyKind.Found) with { LocationId = Guid.NewGuid(), WitnessUserId = Guid.NewGuid() },
            nameof(RecordCustodyEventsCommand.WitnessUserId));
    }

    [Fact]
    public void Each_act_names_what_it_needs()
    {
        var validator = new RecordCustodyEventsValidator();
        AssertRefused(validator, Batch(EvidenceCustodyKind.Accepted) with { SealIntact = true }, nameof(RecordCustodyEventsCommand.LocationId));
        AssertRefused(validator, Batch(EvidenceCustodyKind.Accepted) with { LocationId = Guid.NewGuid() }, nameof(RecordCustodyEventsCommand.SealIntact));
        AssertRefused(validator, Batch(EvidenceCustodyKind.Rejected), nameof(RecordCustodyEventsCommand.Reason));
        AssertRefused(validator, Batch(EvidenceCustodyKind.ReportedMissing), nameof(RecordCustodyEventsCommand.Reason));
        AssertRefused(validator, Batch(EvidenceCustodyKind.CheckedOut) with { UserId = Guid.NewGuid(), DueOn = new DateOnly(2026, 12, 30) },
            nameof(RecordCustodyEventsCommand.PurposeCode));
        AssertRefused(validator, Batch(EvidenceCustodyKind.CheckedOut) with { UserId = Guid.NewGuid(), PurposeCode = "COURT" },
            nameof(RecordCustodyEventsCommand.DueOn));
        AssertRefused(validator, Batch(EvidenceCustodyKind.CheckedOut) with
        {
            UserId = Guid.NewGuid(), Party = new EvidenceOutsidePartyInput("DPS-LAB", "Analyst Kim"), PurposeCode = "LAB", DueOn = new DateOnly(2026, 12, 30),
        }, nameof(RecordCustodyEventsCommand.UserId));
        AssertRefused(validator, Batch(EvidenceCustodyKind.HandedOver) with { Party = new EvidenceOutsidePartyInput("DPS-LAB", "Analyst Kim") },
            nameof(RecordCustodyEventsCommand.DueOn));
        AssertRefused(validator, Batch(EvidenceCustodyKind.HandedOver) with { UserId = Guid.NewGuid(), DueOn = new DateOnly(2026, 12, 30) },
            nameof(RecordCustodyEventsCommand.DueOn));
        AssertRefused(validator, Batch(EvidenceCustodyKind.Resubmitted), nameof(RecordCustodyEventsCommand.LocationId));
        AssertRefused(validator, Batch(EvidenceCustodyKind.Recounted) with { Values = new EvidenceValuesInput(2) }, nameof(RecordCustodyEventsCommand.WitnessUserId));
        AssertValid(validator, Batch(EvidenceCustodyKind.CheckedOut) with
        {
            Party = new EvidenceOutsidePartyInput("DPS-LAB", "Analyst Kim", "L-55"), PurposeCode = "LAB", DueOn = new DateOnly(2026, 12, 30),
            ExternalReference = "LAB-26-0042",
        });
    }

    [Fact]
    public void An_outside_partys_person_and_reference_fit_their_columns()
    {
        var validator = new RecordCustodyEventsValidator();
        var lab = Batch(EvidenceCustodyKind.CheckedOut) with { PurposeCode = "LAB", DueOn = new DateOnly(2026, 12, 30) };
        AssertRefused(validator, lab with { Party = new EvidenceOutsidePartyInput("DPS-LAB", "") }, "Party.PersonName");
        AssertRefused(validator, lab with { Party = new EvidenceOutsidePartyInput("DPS-LAB", new string('k', 151)) }, "Party.PersonName");
        AssertRefused(validator, lab with { Party = new EvidenceOutsidePartyInput("DPS-LAB", "Analyst Kim", new string('9', 31)) }, "Party.PersonNumber");
        AssertRefused(validator, lab with { Party = new EvidenceOutsidePartyInput("DPS-LAB", "Analyst Kim"), ExternalReference = new string('R', 51) },
            nameof(RecordCustodyEventsCommand.ExternalReference));
    }

    [Fact]
    public void Values_are_counted_for_one_item_at_a_time()
    {
        var validator = new RecordCustodyEventsValidator();
        AssertRefused(validator, Batch(EvidenceCustodyKind.Recounted, 2) with { Values = new EvidenceValuesInput(2), WitnessUserId = Guid.NewGuid() },
            nameof(RecordCustodyEventsCommand.Values));
        AssertRefused(validator, Batch(EvidenceCustodyKind.Accepted, 2) with { LocationId = Guid.NewGuid(), SealIntact = true, Values = new EvidenceValuesInput(2) },
            nameof(RecordCustodyEventsCommand.Values));
        AssertValid(validator, Batch(EvidenceCustodyKind.Accepted, 2) with { LocationId = Guid.NewGuid(), SealIntact = true });
    }

    [Fact]
    public void A_late_act_in_a_batch_needs_its_reason() =>
        AssertRefused(new RecordCustodyEventsValidator(), Batch(EvidenceCustodyKind.Moved) with { LocationId = Guid.NewGuid(), OccurredAtUtc = LongAgo },
            nameof(RecordCustodyEventsCommand.Reason));

    // ---- Corrections, reclassification, confirmations and notes ----

    [Fact]
    public void A_correction_gives_its_reason_and_each_endpoint_one_place()
    {
        var validator = new CorrectCustodyEventValidator();
        AssertRefused(validator, new CorrectCustodyEventCommand(Guid.NewGuid(), Guid.NewGuid(), ""), nameof(CorrectCustodyEventCommand.Reason));
        AssertRefused(validator, new CorrectCustodyEventCommand(Guid.NewGuid(), Guid.NewGuid(), "Wrong shelf",
            To: new EvidenceEndpointInput(LocationId: Guid.NewGuid(), UserId: Guid.NewGuid())), "To");
        AssertRefused(validator, new CorrectCustodyEventCommand(Guid.NewGuid(), Guid.NewGuid(), "Wrong shelf", From: new EvidenceEndpointInput()), "From");
        AssertValid(validator, new CorrectCustodyEventCommand(Guid.NewGuid(), Guid.NewGuid(), "Wrong shelf",
            To: new EvidenceEndpointInput(LocationId: Guid.NewGuid())));
    }

    [Fact]
    public void A_reclassification_says_why_and_names_a_known_class()
    {
        var validator = new RequestReclassificationValidator();
        var request = new RequestReclassificationCommand(Guid.NewGuid(), EvidenceCustodyReason.Safekeeping, "Currency", "Owner identified");
        AssertValid(validator, request);
        AssertRefused(validator, request with { Reason = "" }, nameof(RequestReclassificationCommand.Reason));
        AssertRefused(validator, request with { RetentionClass = "Cash" }, nameof(RequestReclassificationCommand.RetentionClass));
        AssertValid(validator, request with { RetentionClass = "currency", Values = new EvidenceValuesInput(1, CurrencyAmount: 20m) });
        AssertRefused(validator, request with { Values = new EvidenceValuesInput(1, CurrencyAmount: 20.001m) }, "Values.CurrencyAmount");
    }

    [Fact]
    public void Declining_a_reclassification_needs_the_reason()
    {
        var validator = new ConfirmReclassificationValidator();
        AssertRefused(validator, new ConfirmReclassificationCommand(Guid.NewGuid(), Guid.NewGuid(), Confirm: false),
            nameof(ConfirmReclassificationCommand.Reason));
        AssertValid(validator, new ConfirmReclassificationCommand(Guid.NewGuid(), Guid.NewGuid(), Confirm: true));
    }

    [Fact]
    public void A_confirmation_names_the_item_and_the_act()
    {
        AssertRefused(new ConfirmEvidenceActValidator(), new ConfirmEvidenceActCommand(Guid.Empty, Guid.NewGuid()), nameof(ConfirmEvidenceActCommand.ItemId));
        AssertRefused(new ConfirmEvidenceActValidator(), new ConfirmEvidenceActCommand(Guid.NewGuid(), Guid.Empty), nameof(ConfirmEvidenceActCommand.EventId));
    }

    [Fact]
    public void Notes_fit_their_column_with_a_version() =>
        AssertRefused(new UpdateEvidenceNotesValidator(), new UpdateEvidenceNotesCommand(Guid.NewGuid(), new string('n', 2001), 3),
            nameof(UpdateEvidenceNotesCommand.Notes));

    [Fact]
    public void The_list_takes_its_sorts_and_known_codes_only()
    {
        var validator = new GetEvidenceItemsPageValidator();
        foreach (var sort in EvidenceListSortFields.All)
            AssertValid(validator, new GetEvidenceItemsPageQuery(SortField: sort));
        AssertRefused(validator, new GetEvidenceItemsPageQuery(SortField: "location"), nameof(GetEvidenceItemsPageQuery.SortField));
        AssertRefused(validator, new GetEvidenceItemsPageQuery(RetentionClass: "Cash"), nameof(GetEvidenceItemsPageQuery.RetentionClass));
        AssertRefused(validator, new GetEvidenceItemsPageQuery(OwnerId: Guid.NewGuid()), nameof(GetEvidenceItemsPageQuery.OwnerType));
        AssertRefused(new FindEvidenceByTagValidator(), new FindEvidenceByTagQuery("A:1"), nameof(FindEvidenceByTagQuery.Tag));
    }
}
