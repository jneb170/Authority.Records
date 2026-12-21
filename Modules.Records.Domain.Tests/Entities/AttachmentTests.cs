using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>Roadmap 1.8, D4, D7 and D8: the attachment record (the spec's "Domain" tests, without clearing, A1).</summary>
public sealed class AttachmentTests
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly Guid IncidentId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private const string Hash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    private static AttachmentDetails Details(string? type = "ScenePhotograph", string title = "Front door", string? description = "The forced lock.",
        DateTime? takenAtUtc = null) => new(type, title, description, takenAtUtc);

    private static AttachmentFile File(string name = "IMG_0042.jpg", string contentType = "image/jpeg", long size = 2_048, string sha256 = Hash) =>
        new(name, contentType, size, sha256);

    private static Attachment Create(
        string ownerType = AttachmentOwnerTypes.Incident,
        int sequence = 3,
        AttachmentDetails? details = null,
        AttachmentFile? file = null,
        string scanStatus = AttachmentScanStatuses.NotScanned) =>
        new AttachmentFactory().Create(JurisdictionId, AgencyId, ownerType, IncidentId, sequence, details ?? Details(), file ?? File(), scanStatus, UserId);

    [Fact]
    public void The_factory_sets_every_field_and_raises_the_added_event_without_the_file_name()
    {
        var takenAt = new DateTime(2026, 12, 1, 14, 30, 0, DateTimeKind.Utc);
        var attachment = Create(details: Details(" ScenePhotograph ", "  Front door  ", "  The forced lock.  ", takenAt),
            file: File(sha256: Hash.ToUpperInvariant()));

        Assert.NotEqual(Guid.Empty, attachment.Id);
        Assert.Equal(JurisdictionId, attachment.JurisdictionId);
        Assert.Equal(AgencyId, attachment.AgencyId);
        Assert.Equal(AttachmentOwnerTypes.Incident, attachment.OwnerType);
        Assert.Equal(IncidentId, attachment.OwnerId);
        Assert.Equal(3, attachment.Sequence);
        Assert.Equal("INC-A3", attachment.Reference);
        Assert.Equal("ScenePhotograph", attachment.TypeCode);
        Assert.Equal("Front door", attachment.Title);
        Assert.Equal("The forced lock.", attachment.Description);
        Assert.Equal(takenAt, attachment.TakenAtUtc);
        Assert.Equal("IMG_0042.jpg", attachment.OriginalFileName);
        Assert.Equal(RecordFileKinds.Image, attachment.FileKind);
        Assert.Equal("image/jpeg", attachment.ContentType);
        Assert.Equal(2_048, attachment.SizeBytes);
        Assert.Equal(Hash, attachment.Sha256);
        Assert.Equal(AttachmentScanStatuses.NotScanned, attachment.ScanStatus);
        Assert.Matches($"^att/{JurisdictionId:N}/{AgencyId:N}/20[0-9]{{2}}/(0[1-9]|1[0-2])/{attachment.Id:N}$", attachment.StorageKey);
        Assert.Null(attachment.ClearedOfProtectedNamesByUserId);
        Assert.Null(attachment.ClearedOfProtectedNamesAtUtc);
        Assert.Null(attachment.PreviousReference);
        Assert.False(attachment.IsRemoved);
        Assert.False(attachment.IsDeleted);

        var added = Assert.IsType<AttachmentAddedDomainEvent>(Assert.Single(attachment.DomainEvents));
        Assert.Equal(attachment.Id, added.AttachmentId);
        Assert.Equal((AttachmentOwnerTypes.Incident, IncidentId, 3), (added.OwnerType, added.OwnerId, added.Sequence));
        Assert.Equal(("ScenePhotograph", "Front door", "The forced lock."), (added.TypeCode, added.AttachmentTitle, added.AttachmentDescription));
        Assert.Equal((RecordFileKinds.Image, 2_048L, Hash), (added.FileKind, added.SizeBytes, added.Sha256));
        Assert.Equal(UserId, added.UserId);
        Assert.Equal(takenAt, added.TakenAtUtc);
        // D22: the original name is where a protected name is most likely typed; no event carries it.
        Assert.DoesNotContain(typeof(AttachmentAddedDomainEvent).GetProperties(), p => p.Name.Contains("FileName", StringComparison.Ordinal));
    }

    [Fact]
    public void The_store_key_has_the_gregorian_year_and_month_under_any_culture()
    {
        // D14's form is read by the sweeper, the re-scan and any storage rule: never a Buddhist or Hijri year.
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            foreach (var culture in new[] { "th-TH", "ar-SA", "en-US" })
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
                Assert.Equal($"att/{JurisdictionId:N}/{AgencyId:N}/2026/12/{IncidentId:N}",
                    Attachment.StorageKeyFor(JurisdictionId, AgencyId, new DateTime(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc), IncidentId));
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(AttachmentOwnerTypes.Incident, "INC-A1")]
    [InlineData(AttachmentOwnerTypes.Arrest, "ARR-A1")]
    [InlineData(AttachmentOwnerTypes.Citation, "CIT-A1")]
    [InlineData(AttachmentOwnerTypes.Case, "CASE-A1")]
    [InlineData(AttachmentOwnerTypes.Name, "NAME-A1")]
    [InlineData(AttachmentOwnerTypes.Location, "LOC-A1")]
    [InlineData(AttachmentOwnerTypes.Property, "PROP-A1")]
    [InlineData(AttachmentOwnerTypes.Vehicle, "VEH-A1")]
    public void Each_owner_type_has_its_reference_prefix(string ownerType, string reference) =>
        Assert.Equal(reference, Create(ownerType, sequence: 1).Reference);

    [Fact]
    public void A_pdf_is_known_by_its_content_type_and_an_unknown_one_is_refused()
    {
        Assert.Equal(RecordFileKinds.Pdf, Create(file: File("statement.pdf", "application/pdf")).FileKind);
        Assert.Equal("attachment.kind", Assert.Throws<DomainException>(() => Create(file: File("page.html", "text/html"))).Code);
    }

    [Fact]
    public void An_unknown_owner_type_an_empty_file_or_a_bad_hash_is_refused()
    {
        Assert.Equal("attachment.owner", Assert.Throws<DomainException>(() => Create("EvidenceItem")).Code);
        Assert.Equal("attachment.empty", Assert.Throws<DomainException>(() => Create(file: File(size: 0))).Code);
        Assert.Throws<ArgumentException>(() => Create(file: File(sha256: "abc")));
        Assert.Throws<ArgumentException>(() => Create(file: File(sha256: new string('g', 64))));
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(sequence: 0));
        Assert.Throws<ArgumentException>(() => Create(scanStatus: "Infected"));
    }

    [Theory]
    [InlineData("C:\\Users\\jdoe\\Pictures\\scene.jpg", "scene.jpg")]
    [InlineData("/home/jdoe/scene.jpg", "scene.jpg")]
    [InlineData("../../etc/scene.jpg", "scene.jpg")]
    [InlineData("  scene\r\n.jpg\t ", "scene.jpg")]
    [InlineData("photo\u202Egpj.exe", "photogpj.exe")]
    [InlineData("scan\u0000\u001F 1.pdf", "scan 1.pdf")]
    [InlineData("scene\U000E0001\U000E0041.jpg", "scene.jpg")]
    public void The_file_name_loses_its_path_and_control_characters(string given, string kept) =>
        Assert.Equal(kept, Create(file: File(name: given)).OriginalFileName);

    [Fact]
    public void A_lone_half_of_a_surrogate_pair_in_the_file_name_reads_as_the_replacement_character() =>
        // Built here, not in InlineData, which cannot carry an ill-formed string through test discovery.
        Assert.Equal("scan\uFFFD.pdf", Create(file: File(name: "scan" + (char)0xD800 + ".pdf")).OriginalFileName);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("folder/")]
    [InlineData("..")]
    [InlineData("\u202E\u0007")]
    public void A_file_name_with_nothing_left_is_refused(string given) =>
        Assert.Equal("attachment.file-name", Assert.Throws<DomainException>(() => Create(file: File(name: given))).Code);

    [Fact]
    public void A_file_name_over_255_characters_is_refused_and_255_is_kept()
    {
        Assert.Equal(255, Create(file: File(name: new string('a', 251) + ".jpg")).OriginalFileName.Length);
        Assert.Equal("attachment.file-name", Assert.Throws<DomainException>(() => Create(file: File(name: new string('a', 252) + ".jpg"))).Code);
    }

    [Fact]
    public void The_details_are_checked_a_type_may_be_left_blank_and_blank_text_is_null()
    {
        Assert.Equal("attachment.title", Assert.Throws<DomainException>(() => Create(details: Details(title: "  "))).Code);
        Assert.Equal("attachment.title", Assert.Throws<DomainException>(() => Create(details: Details(title: new string('t', 121)))).Code);
        Assert.Equal("attachment.description", Assert.Throws<DomainException>(() => Create(details: Details(description: new string('d', 2001)))).Code);
        Assert.Equal("attachment.type", Assert.Throws<DomainException>(() => Create(details: Details(type: new string('c', 101)))).Code);
        Assert.Equal("attachment.title", Assert.Throws<DomainException>(() => Create(details: Details(title: "Scene\u0000photo"))).Code);
        Assert.Equal("attachment.title", Assert.Throws<DomainException>(() => Create(details: Details(title: "Scene\nphoto"))).Code);
        Assert.Equal("attachment.title", Assert.Throws<DomainException>(() => Create(details: Details(title: "Scene\tphoto"))).Code);
        Assert.Equal("attachment.title", Assert.Throws<DomainException>(() => Create(details: Details(title: "Scene\u2028photo"))).Code);
        Assert.Equal("attachment.title", Assert.Throws<DomainException>(() => Create(details: Details(title: "Statement\u202Efdp.exe"))).Code);
        Assert.Equal("attachment.description", Assert.Throws<DomainException>(() => Create(details: Details(description: "Signed \u2066by\u2069 him"))).Code);
        Assert.Equal("attachment.title", Assert.Throws<DomainException>(() => Create(details: Details(title: "Scene" + (char)0xDC00))).Code);
        Assert.Equal("Scene \U0001F4F7", Create(details: Details(title: "Scene \U0001F4F7")).Title);
        Assert.Equal("attachment.description", Assert.Throws<DomainException>(() => Create(details: Details(description: "Front\u001B[2Jdoor"))).Code);
        Assert.Equal("Front door.\r\n\tTaken from the street.", Create(details: Details(description: "Front door.\r\n\tTaken from the street.")).Description);

        var untyped = Create(details: Details(type: "  ", title: new string('t', 120), description: " "));
        Assert.Null(untyped.TypeCode);
        Assert.Null(untyped.Description);
        Assert.Equal(120, untyped.Title.Length);
    }

    [Fact]
    public void Its_details_change_and_its_file_does_not()
    {
        var attachment = Create();
        var (key, hash, size, kind, name) = (attachment.StorageKey, attachment.Sha256, attachment.SizeBytes, attachment.FileKind, attachment.OriginalFileName);
        attachment.ClearDomainEvents();
        var takenAt = new DateTime(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

        attachment.UpdateDetails(Details("InjuryPhotograph", "Left forearm", null, takenAt), UserId);

        Assert.Equal(("InjuryPhotograph", "Left forearm", (string?)null, (DateTime?)takenAt),
            (attachment.TypeCode, attachment.Title, attachment.Description, attachment.TakenAtUtc));
        Assert.Equal((key, hash, size, kind, name), (attachment.StorageKey, attachment.Sha256, attachment.SizeBytes, attachment.FileKind, attachment.OriginalFileName));
        var changed = Assert.IsType<AttachmentDetailsChangedDomainEvent>(Assert.Single(attachment.DomainEvents));
        Assert.Equal(("InjuryPhotograph", "Left forearm", (string?)null, (DateTime?)takenAt, 3),
            (changed.TypeCode, changed.AttachmentTitle, changed.AttachmentDescription, changed.TakenAtUtc, changed.Sequence));
        // The file's facts are set once: nothing outside the factory can write them.
        foreach (var property in new[] { nameof(Attachment.StorageKey), nameof(Attachment.Sha256), nameof(Attachment.SizeBytes),
                     nameof(Attachment.FileKind), nameof(Attachment.ContentType), nameof(Attachment.OriginalFileName) })
            Assert.False(typeof(Attachment).GetProperty(property)!.SetMethod!.IsPublic, property);
    }

    [Fact]
    public void Saving_the_same_details_records_nothing()
    {
        var attachment = Create();
        attachment.ClearDomainEvents();

        attachment.UpdateDetails(Details(" ScenePhotograph", "Front door ", "The forced lock."), UserId);

        Assert.Empty(attachment.DomainEvents);
    }

    [Fact]
    public void It_is_removed_with_a_reason_and_restored()
    {
        var attachment = Create();
        attachment.ClearDomainEvents();
        var remover = Guid.NewGuid();

        Assert.Equal("attachment.reason", Assert.Throws<DomainException>(() => attachment.Remove(" Oops ", remover)).Code);
        Assert.Equal("attachment.reason", Assert.Throws<DomainException>(() => attachment.Remove(new string('r', 501), remover)).Code);
        Assert.Equal("attachment.reason", Assert.Throws<DomainException>(() => attachment.Remove("Wrong\u0000incident", remover)).Code);
        Assert.Equal("attachment.reason", Assert.Throws<DomainException>(() => attachment.Remove("Wrong \u202Etnedicni", remover)).Code);
        attachment.Remove("  Wrong incident: belongs on 26-000124.  ", remover);

        Assert.True(attachment.IsRemoved);
        Assert.True(attachment.IsDeleted);
        Assert.Equal(remover, attachment.RemovedByUserId);
        Assert.NotNull(attachment.RemovedAtUtc);
        Assert.Equal("Wrong incident: belongs on 26-000124.", attachment.RemovedReason);
        var removed = Assert.IsType<AttachmentRemovedDomainEvent>(Assert.Single(attachment.DomainEvents));
        Assert.Equal(("Wrong incident: belongs on 26-000124.", remover, 3), (removed.RemovedReason, removed.UserId, removed.Sequence));

        Assert.Equal("attachment.removed", Assert.Throws<DomainException>(() => attachment.Remove("Again, twice.", remover)).Code);
        Assert.Equal("attachment.removed", Assert.Throws<DomainException>(() => attachment.UpdateDetails(Details(), UserId)).Code);

        attachment.ClearDomainEvents();
        attachment.Restore(UserId);

        Assert.False(attachment.IsRemoved);
        Assert.False(attachment.IsDeleted);
        Assert.Null(attachment.RemovedByUserId);
        Assert.Null(attachment.RemovedAtUtc);
        Assert.Null(attachment.RemovedReason);
        Assert.IsType<AttachmentRestoredDomainEvent>(Assert.Single(attachment.DomainEvents));
        Assert.Equal("attachment.not-removed", Assert.Throws<DomainException>(() => attachment.Restore(UserId)).Code);
    }

    [Fact]
    public void It_is_never_deleted_without_a_reason() =>
        Assert.Equal("attachment.delete", Assert.Throws<DomainException>(() => Create().SoftDelete(UserId)).Code);

    [Fact]
    public void An_incidents_or_a_cases_file_is_cleared_and_its_clearance_withdrawn_with_a_reason()
    {
        var clearer = Guid.NewGuid();
        var at = new DateTime(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
        foreach (var ownerType in new[] { AttachmentOwnerTypes.Incident, AttachmentOwnerTypes.Case })
        {
            var attachment = Create(ownerType);
            attachment.ClearDomainEvents();

            attachment.ClearOfProtectedNames(clearer, at);

            Assert.Equal((clearer, at), (attachment.ClearedOfProtectedNamesByUserId, attachment.ClearedOfProtectedNamesAtUtc));
            var cleared = Assert.IsType<AttachmentClearedOfProtectedNamesDomainEvent>(Assert.Single(attachment.DomainEvents));
            Assert.Equal((attachment.Id, ownerType, 3, clearer), (cleared.AttachmentId, cleared.OwnerType, cleared.Sequence, cleared.UserId));

            attachment.ClearDomainEvents();
            Assert.Equal("attachment.reason", Assert.Throws<DomainException>(() => attachment.WithdrawClearance("No", clearer)).Code);
            attachment.WithdrawClearance("  It shows the victim's car.  ", clearer);

            Assert.Null(attachment.ClearedOfProtectedNamesByUserId);
            Assert.Null(attachment.ClearedOfProtectedNamesAtUtc);
            var withdrawn = Assert.IsType<AttachmentClearanceWithdrawnDomainEvent>(Assert.Single(attachment.DomainEvents));
            Assert.Equal("It shows the victim's car.", withdrawn.WithdrawnReason);
            Assert.Equal("attachment.not-cleared", Assert.Throws<DomainException>(() => attachment.WithdrawClearance("Again, twice.", clearer)).Code);
        }
    }

    [Theory]
    [InlineData(AttachmentOwnerTypes.Name)]
    [InlineData(AttachmentOwnerTypes.Arrest)]
    [InlineData(AttachmentOwnerTypes.Citation)]
    [InlineData(AttachmentOwnerTypes.Location)]
    [InlineData(AttachmentOwnerTypes.Property)]
    [InlineData(AttachmentOwnerTypes.Vehicle)]
    public void Only_an_incidents_or_a_cases_file_is_cleared(string ownerType)
    {
        var attachment = Create(ownerType);

        var refused = Assert.Throws<DomainException>(() => attachment.ClearOfProtectedNames(UserId, DateTime.UtcNow));

        Assert.Equal(Attachment.ClearOwnerCode, refused.Code);
        Assert.Null(attachment.ClearedOfProtectedNamesAtUtc);
    }

    [Fact]
    public void A_removed_file_is_not_cleared()
    {
        var attachment = Create();
        attachment.Remove("Wrong incident entirely.", UserId);

        Assert.Equal("attachment.removed", Assert.Throws<DomainException>(() => attachment.ClearOfProtectedNames(UserId, DateTime.UtcNow)).Code);
    }

    [Fact]
    public void A_names_file_moves_to_another_name_keeping_its_old_reference()
    {
        var attachment = Create(AttachmentOwnerTypes.Name, sequence: 2);
        attachment.ClearDomainEvents();
        var survivor = Guid.NewGuid();
        var mergeId = Guid.NewGuid();

        attachment.MoveToName(survivor, 5, mergeId, UserId);

        Assert.Equal((survivor, 5, "NAME-A5", "NAME-A2"), (attachment.OwnerId, attachment.Sequence, attachment.Reference, attachment.PreviousReference));
        var moved = Assert.IsType<AttachmentMovedDomainEvent>(Assert.Single(attachment.DomainEvents));
        Assert.Equal((survivor, 5, IncidentId, 2, mergeId), (moved.OwnerId, moved.Sequence, moved.PreviousOwnerId, moved.PreviousSequence, moved.MergeId));

        // Back under the reference it had, by the merge's undoing.
        attachment.MoveToName(IncidentId, 2, mergeId, UserId);
        Assert.Equal((IncidentId, "NAME-A2", "NAME-A5"), (attachment.OwnerId, attachment.Reference, attachment.PreviousReference));

        Assert.Equal("attachment.move", Assert.Throws<DomainException>(() => Create().MoveToName(survivor, 1, mergeId, UserId)).Code);
    }

    [Fact]
    public void A_new_title_or_description_withdraws_a_clearance_and_a_new_type_or_time_does_not()
    {
        var attachment = Create(AttachmentOwnerTypes.Incident);
        attachment.ClearOfProtectedNames(UserId, DateTime.UtcNow);
        attachment.ClearDomainEvents();

        attachment.UpdateDetails(new AttachmentDetails("Receipt", attachment.Title, attachment.Description, null), UserId);
        Assert.NotNull(attachment.ClearedOfProtectedNamesAtUtc);
        Assert.IsType<AttachmentDetailsChangedDomainEvent>(Assert.Single(attachment.DomainEvents));

        attachment.UpdateDetails(new AttachmentDetails("Receipt", "Named in the title", attachment.Description, null), UserId);
        Assert.Null(attachment.ClearedOfProtectedNamesAtUtc);
        Assert.Null(attachment.ClearedOfProtectedNamesByUserId);
        var withdrawn = Assert.IsType<AttachmentClearanceWithdrawnDomainEvent>(attachment.DomainEvents.Last());
        Assert.Equal(Attachment.ClearanceWithdrawnByEditReason, withdrawn.WithdrawnReason);
    }
}
