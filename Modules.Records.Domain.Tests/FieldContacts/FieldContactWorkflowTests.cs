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
/// What happens to a field contact after it is entered (roadmap 1.17, PR 4a): changing it, submitting, reviewing and returning
/// it, tying it to a report, and moving a person on it to another name record; and what the events of each leave out.
/// </summary>
public sealed class FieldContactWorkflowTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Reviewer = Guid.NewGuid();
    private static readonly Guid Reason = Guid.NewGuid();
    private static readonly Guid Place = Guid.NewGuid();
    private static readonly Guid Frisk = Guid.NewGuid();
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly AgencyLocalTime ContactedAt = AgencyLocalTime.FromLocal(new DateTime(2026, 7, 14, 22, 30, 0), Central);

    private static readonly UserModificationContext ByOfficer = new(Officer);
    private static readonly UserModificationContext ByReviewer = new(Reviewer);

    /// <summary>The recommended settings: only a detention and a stop need a legal basis; a frisk needs its own.</summary>
    private static readonly FieldContactSubmitRules Rules =
        new([FieldContactKind.Detention, FieldContactKind.MotorVehicleStop], new HashSet<Guid> { Frisk });

    private static Name Person(string given = "Jordan") =>
        new(Jurisdiction, Agency, NameTypes.Person, "Sample", given, null, null,
            null, null, "D1234567", null, 70, 180, null, null, null, "Austin", null, null, null, false, null);

    private static FieldContactPersonInput Identified(Name name, FieldContactPersonRole role = FieldContactPersonRole.Contacted) =>
        new() { Role = role, NameId = name.Id, Snapshot = ReportPersonSnapshot.Of(name, "100 Main St, Austin", Officer) };

    private static FieldContactPersonInput Unidentified() =>
        new() { Role = FieldContactPersonRole.Contacted, DescriptionAtTime = "Tall, green jacket" };

    private static FieldContactDetails Details(FieldContactKind kind = FieldContactKind.Consensual) => new()
    {
        Kind = kind, ReasonId = Reason, ContactedAt = ContactedAt, LocationId = Place, Persons = [Unidentified()],
    };

    private static FieldContactDetails Stop() => Details(FieldContactKind.MotorVehicleStop) with
    {
        LegalBasis = "Ran the red light at 5th and Lamar",
        Vehicles = [new() { PlateNumber = "ABC1234", PlateStateCode = "TX" }],
        Persons = [new() { Role = FieldContactPersonRole.Driver, DescriptionAtTime = "Would not say who they were", VehicleNumber = 1 }],
    };

    /// <summary>A draft its officer has open, with the events of entering it cleared.</summary>
    private static FieldContact Draft(FieldContactDetails? details = null)
    {
        var contact = new FieldContactFactory().Create(Jurisdiction, Agency, details ?? Details(), Officer);
        contact.AcquireLock(ByOfficer, LockTimeout);
        contact.ClearDomainEvents();
        return contact;
    }

    private static FieldContact Submitted(FieldContactDetails? details = null)
    {
        var contact = Draft(details);
        contact.Submit(Rules, ByOfficer);
        contact.ClearDomainEvents();
        return contact;
    }

    private static void HandTo(FieldContact contact, UserModificationContext from, UserModificationContext to)
    {
        contact.ReleaseLock(from);
        contact.AcquireLock(to, LockTimeout);
        contact.ClearDomainEvents();
    }

    /// <summary>The details that say what the contact says now, its lines kept.</summary>
    private static FieldContactDetails AsItIs(FieldContact c) => new()
    {
        Kind = c.Kind, ReasonId = c.ReasonId, ContactedAt = AgencyLocalTime.FromUtc(c.ContactedAtUtc, Central), EndedAtUtc = c.EndedAtUtc,
        LocationId = c.LocationId!.Value, LocationDetail = c.LocationDetail, LegalBasis = c.LegalBasis, Narrative = c.Narrative,
        Vehicles = c.Vehicles.Select(v => new FieldContactVehicleInput
        {
            LineId = v.Id, VehicleId = v.VehicleId, Snapshot = v.Snapshot, PlateNumber = v.PlateNumber, PlateStateCode = v.PlateStateCode, Description = v.Description,
        }).ToList(),
        Persons = c.Persons.Select(p => new FieldContactPersonInput
        {
            LineId = p.Id, Role = p.Role, NameId = p.NameId, Snapshot = p.Snapshot, EstimatedAgeLow = p.EstimatedAgeLow, EstimatedAgeHigh = p.EstimatedAgeHigh,
            DescriptionAtTime = p.DescriptionAtTime,
            VehicleNumber = p.InVehicleLineId is { } line ? c.Vehicles.Single(v => v.Id == line).Sequence : null,
        }).ToList(),
        Actions = c.Actions.Select(a => new FieldContactActionInput(a.ActionId, a.Basis)).ToList(),
    };

    private static DomainException Refused(string code, Action act)
    {
        var refused = Assert.Throws<DomainException>(act);
        Assert.Equal(code, refused.Code);
        return refused;
    }

    // ---- Submitting ----

    public static TheoryData<string, FieldContactDetails, string> Incomplete() => new()
    {
        { "a detention without its basis", Details(FieldContactKind.Detention), "Give the legal basis for the contact." },
        { "a stop without its reason", Stop() with { ReasonId = null }, "Give the reason for the contact." },
        { "a stop without its basis", Stop() with { LegalBasis = null }, "Give the legal basis for the stop, or link the citation it led to." },
        { "a stop without a vehicle", Stop() with { Vehicles = [], Persons = [Unidentified() with { Role = FieldContactPersonRole.Driver }] }, "A stop needs the vehicle and its driver." },
        { "a stop with nobody driving", Stop() with { Persons = [Unidentified() with { Role = FieldContactPersonRole.Passenger, VehicleNumber = 1 }] }, "A stop needs the vehicle and its driver." },
        { "a driver in no vehicle", Stop() with { Persons = [Unidentified() with { Role = FieldContactPersonRole.Driver }] }, "A stop needs the vehicle and its driver." },
        { "a frisk without its basis", Details() with { Actions = [new(Frisk)] }, "Give the basis for each frisk and search." },
        {
            "everything missing at once", Details(FieldContactKind.MotorVehicleStop) with { ReasonId = null, Actions = [new(Frisk)] },
            "Give the reason for the contact. Give the legal basis for the stop, or link the citation it led to. "
            + "A stop needs the vehicle and its driver. Give the basis for each frisk and search."
        },
    };

    [Theory]
    [MemberData(nameof(Incomplete))]
    public void A_draft_is_kept_incomplete_but_not_submitted(string what, FieldContactDetails details, string missing)
    {
        var contact = Draft(details);

        Assert.True(missing == Refused(FieldContact.IncompleteCode, () => contact.Submit(Rules, ByOfficer)).Message, what);
        Assert.Equal((FieldContactStatus.Draft, null), (contact.ContactStatus, contact.SubmittedAtUtc));
        Assert.Empty(contact.DomainEvents);
    }

    [Fact]
    public void The_agency_may_ask_for_a_basis_of_other_kinds_too_but_never_of_fewer()
    {
        var stricter = Rules with { BasisRequiredKinds = [FieldContactKind.Consensual] };
        Refused(FieldContact.IncompleteCode, () => Draft().Submit(stricter, ByOfficer));
        Refused(FieldContact.IncompleteCode, () => Draft(Details(FieldContactKind.Detention)).Submit(stricter, ByOfficer));
        Assert.Empty(Draft(Details() with { LegalBasis = "Agreed to talk" }).MissingForSubmit(stricter));
        // An action the agency does not call a frisk or a search needs none.
        Assert.Empty(Draft(Details() with { Actions = [new(Guid.NewGuid())] }).MissingForSubmit(Rules));
    }

    [Fact]
    public void A_linked_citation_is_a_stops_basis_and_a_linked_arrest_or_incident_is_not()
    {
        var contact = Draft(Stop() with { LegalBasis = null });
        contact.AddLink(InvolvementOwnerTypes.Arrest, Guid.NewGuid(), null, ByOfficer);
        contact.AddLink(InvolvementOwnerTypes.Incident, Guid.NewGuid(), null, ByOfficer);
        Refused(FieldContact.IncompleteCode, () => contact.Submit(Rules, ByOfficer));

        var citation = Guid.NewGuid();
        contact.AddLink(InvolvementOwnerTypes.Citation, citation, null, ByOfficer);
        contact.Submit(Rules, ByOfficer);
        Refused(FieldContact.IncompleteCode, () => contact.RemoveLink(InvolvementOwnerTypes.Citation, citation, Rules, null, ByOfficer));

        // It says nothing for a detention, which is not what the citation was written for.
        var detention = Draft(Details(FieldContactKind.Detention));
        detention.AddLink(InvolvementOwnerTypes.Citation, citation, null, ByOfficer);
        Refused(FieldContact.IncompleteCode, () => detention.Submit(Rules, ByOfficer));
    }

    [Fact]
    public void A_tie_is_taken_from_a_submitted_contact_unless_that_is_what_leaves_it_incomplete()
    {
        var (incident, citation) = (Guid.NewGuid(), Guid.NewGuid());
        var stop = Draft(Stop() with { LegalBasis = null });
        stop.AddLink(InvolvementOwnerTypes.Incident, incident, null, ByOfficer);
        stop.AddLink(InvolvementOwnerTypes.Citation, citation, null, ByOfficer);
        stop.Submit(Rules, ByOfficer);

        // Its basis is the citation, and only that tie holds it.
        Refused(FieldContact.IncompleteCode, () => stop.RemoveLink(InvolvementOwnerTypes.Citation, citation, Rules, null, ByOfficer));

        // The citation deleted since: the stop lacks its basis with the ties or without them.
        var deleted = Draft(Stop() with { LegalBasis = null });
        deleted.AddLink(InvolvementOwnerTypes.Incident, incident, null, ByOfficer);
        deleted.AddLink(InvolvementOwnerTypes.Citation, citation, null, ByOfficer);
        deleted.Submit(Rules, ByOfficer);
        var since = Rules with { DeletedLinks = new HashSet<Guid> { citation } };
        Assert.True(deleted.RemoveLink(InvolvementOwnerTypes.Incident, incident, since, null, ByOfficer));
        Assert.True(deleted.RemoveLink(InvolvementOwnerTypes.Citation, citation, since, null, ByOfficer));
        Assert.Equal(FieldContactStatus.Submitted, deleted.ContactStatus);
    }

    [Fact]
    public void Submitting_reviewing_and_returning_go_in_that_order_and_each_records_who_and_when()
    {
        var contact = Draft(Stop());
        Refused(FieldContact.StatusCode, () => contact.MarkReviewed(ByOfficer));
        Refused(FieldContact.StatusCode, () => contact.Return("Wrong street", ByOfficer));

        contact.Submit(Rules, ByOfficer);
        Assert.Equal((FieldContactStatus.Submitted, Officer), (contact.ContactStatus, contact.SubmittedByUserId!.Value));
        Assert.NotNull(contact.SubmittedAtUtc);
        var submitted = Assert.IsType<FieldContactSubmittedDomainEvent>(Assert.Single(contact.DomainEvents));
        Assert.Equal((contact.Id, FieldContactKind.MotorVehicleStop, Officer), (submitted.FieldContactId, submitted.Kind, submitted.SubmittedByUserId));
        Refused(FieldContact.StatusCode, () => contact.Submit(Rules, ByOfficer));

        HandTo(contact, ByOfficer, ByReviewer);
        contact.MarkReviewed(ByReviewer);
        Assert.Equal(Reviewer, contact.ReviewedByUserId);
        Assert.NotNull(contact.ReviewedAtUtc);
        Assert.IsType<FieldContactReviewedDomainEvent>(Assert.Single(contact.DomainEvents));
        Refused(FieldContact.StatusCode, () => contact.MarkReviewed(ByReviewer));

        Refused(FieldContact.ReasonRequiredCode, () => contact.Return("  ", ByReviewer));
        contact.ClearDomainEvents();
        var submittedBy = contact.SubmittedByUserId;
        Assert.NotNull(submittedBy);
        contact.Return(" Wrong street ", ByReviewer);
        Assert.Equal((FieldContactStatus.Draft, "Wrong street"), (contact.ContactStatus, contact.ReturnReason));
        Assert.Equal((null, null, null, null), (contact.SubmittedAtUtc, contact.SubmittedByUserId, contact.ReviewedAtUtc, contact.ReviewedByUserId));
        var returned = Assert.IsType<FieldContactReturnedDomainEvent>(Assert.Single(contact.DomainEvents));
        Assert.Equal(("Wrong street", submittedBy), (returned.ReturnReason, returned.SubmittedByUserId));

        // Submitted again, the reason it came back for is no longer the contact's.
        HandTo(contact, ByReviewer, ByOfficer);
        contact.Submit(Rules, ByOfficer);
        Assert.Null(contact.ReturnReason);
    }

    // ---- Changing ----

    [Fact]
    public void A_change_names_the_parts_that_changed_and_nothing_of_what_they_say()
    {
        var name = Person();
        var contact = Draft(Details() with { Persons = [Identified(name)], Narrative = "Spoke for ten minutes." });
        var version = contact.Version;

        var changed = contact.Update(AsItIs(contact) with
        {
            Kind = FieldContactKind.Detention, LegalBasis = "Matched the broadcast", Narrative = "Spoke for twelve minutes.",
            Persons = [AsItIs(contact).Persons[0] with { DescriptionAtTime = "Red cap" }],
            Actions = [new(Frisk, "Bulge at the waistband")],
        }, Rules, "Corrected", ByOfficer);

        Assert.Equal(["Kind", "LegalBasis", "Narrative", FieldContact.PeoplePart, "Actions"], changed);
        Assert.NotEqual(version, contact.Version);
        var raised = Assert.IsType<FieldContactChangedDomainEvent>(Assert.Single(contact.DomainEvents));
        Assert.Equal(changed, raised.Changed);
        Assert.Equal("Corrected", raised.ChangeReason);
        var json = JsonSerializer.Serialize(raised, raised.GetType());
        foreach (var told in new[] { "twelve minutes", "broadcast", "Red cap", "waistband", "Sample", "Jordan", name.Id.ToString() })
            Assert.DoesNotContain(told, json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Saving_what_the_contact_already_says_changes_nothing()
    {
        var contact = Draft(Stop() with { Actions = [new(Frisk, "Bulge")], EndedAtUtc = ContactedAt.Utc.AddMinutes(9), Narrative = "Short." });
        var version = contact.Version;

        Assert.Empty(contact.Update(AsItIs(contact), Rules, null, ByOfficer));

        Assert.Equal(version, contact.Version);
        Assert.Empty(contact.DomainEvents);
    }

    [Fact]
    public void A_line_that_is_kept_keeps_its_id_and_one_left_out_is_gone()
    {
        var (first, second) = (Person("Alex"), Person("Blair"));
        var contact = Draft(Details() with
        {
            Persons = [Identified(first), Identified(second)],
            Vehicles = [new() { PlateNumber = "ABC1234" }, new() { Description = "Dark pickup" }],
        });
        var (kept, keptVehicle) = (contact.Persons[1].Id, contact.Vehicles[1].Id);
        var before = AsItIs(contact);

        Assert.Equal([FieldContact.PeoplePart, "Vehicles"], contact.Update(
            before with { Persons = [before.Persons[1] with { VehicleNumber = 1 }, Unidentified()], Vehicles = [before.Vehicles[1]] }, Rules, null, ByOfficer));

        Assert.Equal((kept, 1, second.Id, keptVehicle),
            (contact.Persons[0].Id, contact.Persons[0].Sequence, contact.Persons[0].NameId!.Value, contact.Persons[0].InVehicleLineId!.Value));
        Assert.Equal((keptVehicle, 1), (Assert.Single(contact.Vehicles).Id, contact.Vehicles[0].Sequence));
        Assert.Equal(2, contact.Persons.Count);

        // A line that is not the contact's, and one named twice, are refused.
        Refused("field-contact.invalid", () => contact.Update(before, Rules, null, ByOfficer));
        var now = AsItIs(contact);
        Refused("field-contact.invalid", () => contact.Update(now with { Persons = [now.Persons[1], now.Persons[1]] }, Rules, null, ByOfficer));
    }

    [Fact]
    public void A_submitted_contact_stays_complete_when_it_is_changed()
    {
        var contact = Submitted(Stop());

        Refused(FieldContact.IncompleteCode, () => contact.Update(AsItIs(contact) with { LegalBasis = " " }, Rules, null, ByOfficer));

        var draft = Draft(Stop());
        Assert.Equal(["LegalBasis"], draft.Update(AsItIs(draft) with { LegalBasis = null }, Rules, null, ByOfficer));
    }

    [Fact]
    public void Every_change_needs_the_callers_lock_and_a_contact_that_is_not_deleted()
    {
        var contact = Submitted(Stop());
        contact.ReleaseLock(ByOfficer);
        Action[] changes =
        [
            () => contact.Update(AsItIs(contact), Rules, null, ByOfficer),
            () => contact.NoteOfficersChanged(Officer, null, null, ByOfficer),
            () => contact.Submit(Rules, ByOfficer),
            () => contact.MarkReviewed(ByOfficer),
            () => contact.Return("Why", ByOfficer),
            () => contact.AddLink(InvolvementOwnerTypes.Arrest, Guid.NewGuid(), null, ByOfficer),
            () => contact.RemoveLink(InvolvementOwnerTypes.Arrest, Guid.NewGuid(), Rules, null, ByOfficer),
        ];
        Assert.All(changes, change => Assert.StartsWith("record.", Assert.Throws<DomainException>(change).Code));

        contact.AcquireLock(ByReviewer, LockTimeout);
        Assert.All(changes, change => Assert.StartsWith("record.", Assert.Throws<DomainException>(change).Code));

        contact.ReleaseLock(ByReviewer);
        contact.SoftDelete(Reviewer, "Entered twice");
        Assert.All(changes, change => Assert.Equal("record.deleted", Assert.Throws<DomainException>(change).Code));
    }

    [Fact]
    public void A_change_of_officers_is_recorded_by_account_and_gives_a_new_version()
    {
        var contact = Draft();
        var version = contact.Version;

        contact.NoteOfficersChanged(Reviewer, Officer, " They made the contact ", ByOfficer);

        Assert.NotEqual(version, contact.Version);
        var raised = Assert.IsType<FieldContactOfficersChangedDomainEvent>(Assert.Single(contact.DomainEvents));
        Assert.Equal((Reviewer, Officer, "They made the contact"),
            (raised.ReportingOfficerUserId!.Value, raised.PreviousReportingOfficerUserId!.Value, raised.ChangeReason));
    }

    // ---- Links ----

    [Fact]
    public void A_link_is_made_once_and_taken_away_once_and_each_gives_a_new_version()
    {
        var contact = Submitted(Stop());
        var arrest = Guid.NewGuid();
        var version = contact.Version;

        Assert.True(contact.AddLink(InvolvementOwnerTypes.Arrest, arrest, "It led to it", ByOfficer));
        Assert.False(contact.AddLink(InvolvementOwnerTypes.Arrest, arrest, "Again", ByOfficer));
        Assert.NotEqual(version, contact.Version);
        var link = Assert.Single(contact.Links);
        Assert.Equal((InvolvementOwnerTypes.Arrest, arrest, Officer), (link.RecordType, link.RecordId, link.LinkedByUserId));
        var linked = Assert.IsType<FieldContactLinkedDomainEvent>(Assert.Single(contact.DomainEvents));
        Assert.Equal((InvolvementOwnerTypes.Arrest, arrest, "It led to it"), (linked.LinkedRecordType, linked.LinkedRecordId, linked.LinkReason));

        contact.ClearDomainEvents();
        version = contact.Version;
        // The same id as another kind of record is another record.
        Assert.False(contact.RemoveLink(InvolvementOwnerTypes.Citation, arrest, Rules, null, ByOfficer));
        Assert.True(contact.RemoveLink(InvolvementOwnerTypes.Arrest, arrest, Rules, "Another person's", ByOfficer));
        Assert.False(contact.RemoveLink(InvolvementOwnerTypes.Arrest, arrest, Rules, null, ByOfficer));
        Assert.NotEqual(version, contact.Version);
        Assert.Empty(contact.Links);
        Assert.Equal("Another person's", Assert.IsType<FieldContactUnlinkedDomainEvent>(Assert.Single(contact.DomainEvents)).UnlinkReason);
    }

    [Fact]
    public void Only_an_incident_an_arrest_or_a_citation_is_linked_and_only_so_many()
    {
        var contact = Draft();
        Refused("field-contact.invalid", () => contact.AddLink("Warrant", Guid.NewGuid(), null, ByOfficer));
        Refused("field-contact.invalid", () => contact.AddLink(InvolvementOwnerTypes.Arrest, Guid.Empty, null, ByOfficer));
        for (var i = 0; i < FieldContact.MaxLinks; i++)
            contact.AddLink(InvolvementOwnerTypes.Incident, Guid.NewGuid(), null, ByOfficer);
        Refused("field-contact.invalid", () => contact.AddLink(InvolvementOwnerTypes.Incident, Guid.NewGuid(), null, ByOfficer));
    }

    // ---- Moving a person to another name record ----

    [Fact]
    public void A_moved_person_keeps_the_line_and_what_was_recorded_of_them()
    {
        var (from, to) = (Person("Alex"), Person("Blair"));
        var contact = Submitted(Details() with { Persons = [Identified(from)] });
        contact.ReleaseLock(ByOfficer);
        contact.ClearDomainEvents();
        var (line, version, merge) = (contact.Persons[0].Id, contact.Version, Guid.NewGuid());

        Assert.Equal(line, contact.MovePerson(from.Id, to.Id, merge, null, Reviewer, LockTimeout));

        var person = Assert.Single(contact.Persons);
        Assert.Equal((line, to.Id, "Alex"), (person.Id, person.NameId!.Value, person.Snapshot!.FirstName));
        Assert.NotEqual(version, contact.Version);
        Assert.False(contact.Names(from.Id));
        Assert.True(contact.Names(to.Id));
        var raised = Assert.IsType<FieldContactPersonMovedDomainEvent>(Assert.Single(contact.DomainEvents));
        Assert.Equal((merge, null), (raised.MergeId!.Value, raised.MoveReason));
        // The merge's own row says who; the contact's says that it moved.
        var json = JsonSerializer.Serialize(raised, raised.GetType());
        Assert.DoesNotContain(from.Id.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(to.Id.ToString(), json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_person_already_on_the_contact_is_not_there_twice_and_anothers_open_contact_refuses_naming_neither()
    {
        var (from, to) = (Person("Alex"), Person("Blair"));
        var contact = Draft(Details() with { Persons = [Identified(from), Identified(to)] });

        var held = Refused("record.locked", () => contact.MovePerson(from.Id, to.Id, null, "Wrong person", Reviewer, LockTimeout));
        Assert.DoesNotContain("contact", held.Message, StringComparison.OrdinalIgnoreCase);

        contact.ReleaseLock(ByOfficer);
        contact.ClearDomainEvents();
        Assert.Null(contact.MovePerson(from.Id, to.Id, null, "Wrong person", Reviewer, LockTimeout));
        Assert.True(contact.Names(from.Id));
        Assert.Empty(contact.DomainEvents);

        Assert.Throws<InvalidOperationException>(() => contact.MovePerson(Guid.NewGuid(), to.Id, null, null, Reviewer, LockTimeout));
        Refused("name.link.target", () => contact.MovePerson(from.Id, from.Id, null, null, Reviewer, LockTimeout));
    }
}
