using System.Collections;
using System.Reflection;
using System.Text.Json;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Domain.Tests.FieldContacts;

/// <summary>
/// The disposal of field contacts (roadmap 1.17, D20): what a contact forgets for good and what stays of it, and who may confirm a proposal.
/// </summary>
public sealed class FieldContactDisposalTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Proposer = Guid.NewGuid();
    private static readonly Guid Confirmer = Guid.NewGuid();
    private static readonly Guid SearchVehicle = Guid.NewGuid();
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly DateTime Now = new(2029, 8, 1, 18, 30, 0, DateTimeKind.Utc);

    private static readonly FieldContactSubmitRules Texas =
        new([FieldContactKind.Detention, FieldContactKind.MotorVehicleStop], new HashSet<Guid> { SearchVehicle })
        {
            StopCodes = StateProfile.Texas.StopDataCodes, SearchActions = new HashSet<Guid> { SearchVehicle },
        };

    private static readonly FieldContactStopData Answers = new()
    {
        PlaceKind = "CityStreet", RaceOrEthnicityKnownBefore = false, RaceOrEthnicity = "White", RaceOrEthnicitySource = "Determined",
        Gender = "Female", Reason = "MovingTrafficViolation", Searched = true, SearchReason = "Contraband", SearchConsented = false,
        ContrabandFound = true, ContrabandKind = "Alcohol", ContrabandDescription = "Quillfeather's flask", ContrabandLedToArrest = false,
        Result = "Arrest", ArrestBasis = "OutstandingWarrant", OffenseText = "Quillfeather failed to appear", ForceUsed = false,
    };

    /// <summary>A stop at 22:30 on 14 July 2026 in Texas, already the 15th in UTC, with everything a contact can say.</summary>
    private static FieldContact Stop(bool deleted = false)
    {
        var by = new UserModificationContext(Officer);
        var driver = new Name(Jurisdiction, Agency, NameTypes.Person, "Quillfeather", "Ada", null,
            null, null, new DateTime(1990, 5, 20), null, null, null, null, null, null, null, "Austin", null, null, null, false, null);
        var stop = new FieldContactFactory().Create(Jurisdiction, Agency, new FieldContactDetails
        {
            Kind = FieldContactKind.MotorVehicleStop, ReasonId = Guid.NewGuid(),
            ContactedAt = AgencyLocalTime.FromLocal(new DateTime(2026, 7, 14, 22, 30, 0), Central), EndedAtUtc = new DateTime(2026, 7, 15, 3, 50, 0, DateTimeKind.Utc),
            LocationId = Guid.NewGuid(), LocationDetail = "Quillfeather's drive", LegalBasis = "Quillfeather ran the red light", Narrative = "Spoke with Quillfeather",
            Vehicles = [new() { PlateNumber = "ABC1234", PlateStateCode = "TX", Description = "Quillfeather's car" }],
            Persons = [new() { Role = FieldContactPersonRole.Driver, NameId = driver.Id, Snapshot = ReportPersonSnapshot.Of(driver, "Quillfeather's drive", Officer), DescriptionAtTime = "Quillfeather in a red coat", VehicleNumber = 1 }],
            Actions = [new(SearchVehicle, "Quillfeather's flask in plain view")],
        }, Officer);
        stop.AcquireLock(by, TimeSpan.FromMinutes(10));
        stop.RecordStopData(Answers, Texas, null, by);
        stop.AddLink(InvolvementOwnerTypes.Arrest, Guid.NewGuid(), null, by);
        if (deleted)
            stop.SoftDelete(Officer, "Quillfeather was entered twice");
        stop.ClearDomainEvents();
        return stop;
    }

    private static FieldContactDisposal Proposal(bool anotherUser = true, params FieldContact[] contacts) =>
        FieldContactDisposal.Propose(Jurisdiction, Agency, contacts.Length == 0 ? [Stop()] : contacts, " GR1000-26 ", " Past its period ", anotherUser, Now, Proposer);

    private static DomainException Refused(string code, Action act)
    {
        var refused = Assert.Throws<DomainException>(act);
        Assert.Equal(code, refused.Code);
        return refused;
    }

    // ---- What a contact forgets ----

    /// <summary>What stays of a contact, by name. Everything else has to be empty after a disposal: a property added to a contact is settled here.</summary>
    private static readonly HashSet<string> Kept =
    [
        nameof(FieldContact.Id), nameof(FieldContact.JurisdictionId), nameof(FieldContact.AgencyId), nameof(FieldContact.OwningUnitId), nameof(FieldContact.RecordNumber),
        nameof(FieldContact.Kind), nameof(FieldContact.ContactStatus), nameof(FieldContact.Status), nameof(FieldContact.ReasonId), nameof(FieldContact.IsDeleted),
        nameof(FieldContact.CreatedBy), nameof(FieldContact.ModifiedBy), nameof(FieldContact.ModifiedAt), nameof(FieldContact.Version), nameof(FieldContact.RowVersion),
        nameof(FieldContact.ContentVersion), nameof(FieldContact.DisposedAtUtc), nameof(FieldContact.TimeZoneId),
        // The day alone, asked below (when it was entered, in FieldContactDisposalTests of the integration tests: a save stamps it).
        nameof(FieldContact.ContactedAtUtc), nameof(FieldContact.ContactedAtOffsetMinutes), nameof(FieldContact.CreatedAt),
        // The codes alone, asked below.
        nameof(FieldContact.Actions), nameof(FieldContact.StopData), nameof(FieldContact.IsNotableStop),
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_disposed_contact_keeps_its_number_its_day_and_its_codes_and_nothing_that_was_typed(bool deleted)
    {
        var stop = Stop(deleted);
        var answers = stop.StopData!;
        var version = stop.ContentVersion;

        stop.RemovePersonalData(Now, Central);

        foreach (var property in typeof(FieldContact).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => !Kept.Contains(p.Name)))
        {
            var value = property.GetValue(stop);
            var isEmpty = value switch { null or false => true, string => false, IEnumerable some => !some.Cast<object>().Any(), _ => false };
            Assert.True(isEmpty, $"{property.Name} is still {value}.");
        }
        Assert.Equal((Now, deleted), (stop.DisposedAtUtc, stop.IsDeleted));
        Assert.NotEqual(version, stop.ContentVersion);

        // The day by the clock of the contact, and no time of it: 14 July from midnight in Texas.
        Assert.Equal(new DateTime(2026, 7, 14, 5, 0, 0, DateTimeKind.Utc), stop.ContactedAtUtc);
        Assert.Equal(-300, stop.ContactedAtOffsetMinutes);

        Assert.Equal((SearchVehicle, null), Assert.Single(stop.Actions) is var action ? (action.ActionId, action.Basis) : default);
        Assert.Equal(answers with { ContrabandDescription = null, OffenseText = null }, stop.StopData);
        Assert.DoesNotContain("Quillfeather", JsonSerializer.Serialize(stop), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_disposed_contact_raises_no_event_of_its_own_and_is_disposed_of_once()
    {
        var stop = Stop();
        stop.RemovePersonalData(Now, Central);
        Assert.Empty(stop.DomainEvents);
        Refused(FieldContactDisposal.Code, () => stop.RemovePersonalData(Now, Central));
    }

    /// <summary>The day a stop is counted on for the state's yearly report is the one it was on, late at night as at noon.</summary>
    [Fact]
    public void The_day_that_stays_does_not_move_with_the_hour_of_the_contact()
    {
        foreach (var hour in new[] { 0, 4, 5, 12, 18, 19, 23 })
        {
            var contact = new FieldContactFactory().Create(Jurisdiction, Agency, new FieldContactDetails
            {
                Kind = FieldContactKind.Consensual, ReasonId = Guid.NewGuid(), LocationId = Guid.NewGuid(),
                ContactedAt = AgencyLocalTime.FromLocal(new DateTime(2026, 1, 9, hour, 45, 0), Central), Persons = [new() { Role = FieldContactPersonRole.Contacted, DescriptionAtTime = "Tall" }],
            }, Officer);
            contact.RemovePersonalData(Now, Central);
            Assert.Equal(new DateTime(2026, 1, 9), AgencyTimeZone.ToAgencyTime(contact.ContactedAtUtc, Central));
        }
    }

    // ---- The proposal ----

    [Fact]
    public void A_proposal_names_the_schedule_item_the_reason_and_each_contact_by_its_number()
    {
        var stop = Stop();
        var disposal = Proposal(true, stop);

        Assert.Equal((FieldContactDisposalStatuses.Proposed, "GR1000-26", "Past its period", 1, Proposer),
            (disposal.Status, disposal.ScheduleItem, disposal.Reason, disposal.ContactCount, disposal.ProposedByUserId));
        var line = Assert.Single(disposal.Lines);
        Assert.Equal((stop.Id, stop.RecordNumber, 1), (line.FieldContactId, line.RecordNumber, line.Sequence));
        var proposed = Assert.IsType<FieldContactDisposalProposedDomainEvent>(Assert.Single(disposal.DomainEvents));
        Assert.DoesNotContain("Past its period", JsonSerializer.Serialize(proposed), StringComparison.Ordinal);
    }

    [Fact]
    public void A_proposal_asks_for_contacts_a_schedule_item_and_a_reason()
    {
        FieldContactDisposal Propose(FieldContact[] contacts, string item, string reason) =>
            FieldContactDisposal.Propose(Jurisdiction, Agency, contacts, item, reason, true, Now, Proposer);
        Refused(FieldContactDisposal.Code, () => Propose([], "GR1000-26", "Past its period"));
        Refused(FieldContactDisposal.Code, () => Propose([Stop()], " ", "Past its period"));
        Refused(FieldContact.ReasonRequiredCode, () => Propose([Stop()], "GR1000-26", " "));
        Assert.Throws<InvalidOperationException>(() =>
            FieldContactDisposal.Propose(Jurisdiction, Guid.NewGuid(), [Stop()], "GR1000-26", "Past its period", true, Now, Proposer));
    }

    // ---- Who confirms ----

    /// <summary>A second person is needed where the agency asks for one now, and where it did when the disposal was proposed.</summary>
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Who_proposed_a_disposal_confirms_it_only_where_the_agency_never_asked_for_another(bool askedThen, bool askedNow, bool allowed)
    {
        var disposal = Proposal(askedThen);
        Assert.Equal(allowed, disposal.MayBeConfirmedBy(Proposer, askedNow));
        if (allowed)
            disposal.Confirm(disposal.ContentVersion, askedNow, Now, Proposer);
        else
            Refused(FieldContactDisposal.AnotherUserCode, () => disposal.Confirm(disposal.ContentVersion, askedNow, Now, Proposer));
        Assert.Equal(allowed ? FieldContactDisposalStatuses.Confirmed : FieldContactDisposalStatuses.Proposed, disposal.Status);

        Assert.True(Proposal(askedThen).MayBeConfirmedBy(Confirmer, askedNow));
    }

    [Fact]
    public void A_confirmed_disposal_says_who_and_when_and_names_the_contacts_by_number()
    {
        var stop = Stop();
        var disposal = Proposal(true, stop);
        disposal.ClearDomainEvents();
        disposal.Confirm(disposal.ContentVersion, true, Now.AddDays(1), Confirmer);

        Assert.Equal((FieldContactDisposalStatuses.Confirmed, Now.AddDays(1), Confirmer), (disposal.Status, disposal.DecidedAtUtc, disposal.DecidedByUserId));
        var confirmed = Assert.IsType<FieldContactDisposalConfirmedDomainEvent>(Assert.Single(disposal.DomainEvents));
        Assert.Equal([stop.RecordNumber], confirmed.RecordNumbers);
        Assert.DoesNotContain(stop.Id.ToString(), JsonSerializer.Serialize(confirmed), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_disposal_is_confirmed_as_it_was_read_and_decided_once()
    {
        var disposal = Proposal();
        Assert.Throws<RecordVersionConflictException>(() => disposal.Confirm(Guid.NewGuid(), true, Now, Confirmer));
        disposal.Confirm(disposal.ContentVersion, true, Now, Confirmer);
        Refused(FieldContactDisposal.NotOpenCode, () => disposal.Confirm(disposal.ContentVersion, true, Now, Confirmer));
        Refused(FieldContactDisposal.NotOpenCode, () => disposal.Withdraw(Now, Proposer));
        Refused(FieldContactDisposal.NotOpenCode, () => disposal.Reword("Other", "Other"));
    }

    [Fact]
    public void A_withdrawn_disposal_forgets_why_and_is_not_confirmed()
    {
        var disposal = Proposal();
        disposal.Withdraw(Now, Confirmer);
        Assert.Equal((FieldContactDisposalStatuses.Withdrawn, null), (disposal.Status, disposal.Reason));
        Refused(FieldContactDisposal.NotOpenCode, () => disposal.Confirm(disposal.ContentVersion, true, Now, Confirmer));
    }

    [Fact]
    public void What_is_written_again_is_cut_to_its_length()
    {
        var disposal = Proposal();
        disposal.Reword(new string('a', FieldContactDisposal.ScheduleItemMaxLength + 5), new string('b', FieldContactDisposal.ReasonMaxLength + 5));
        Assert.Equal((FieldContactDisposal.ScheduleItemMaxLength, FieldContactDisposal.ReasonMaxLength), (disposal.ScheduleItem.Length, disposal.Reason!.Length));
    }
}
