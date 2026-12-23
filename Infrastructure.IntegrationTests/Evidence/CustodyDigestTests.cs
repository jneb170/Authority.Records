using System.Buffers.Binary;
using System.Text;
using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Roadmap 1.11, D21: the custody digest's canonical form, without a database. Every column of the event row, and of what a
/// <c>Submitted</c> event covers of the item, is in it, each decimal at its column's scale, so a column added later without a new
/// format version fails here; the writer gives the same bytes for a value however the database reads it back; the digest is the
/// custody key's HMAC of the form.
/// </summary>
public sealed class CustodyDigestTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly EvidencePerson Officer = new(Guid.NewGuid(), "Officer Quill", "QL-9");
    private static readonly DateTime Start = new(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc);

    /// <summary>The model as production builds it (PostgreSQL); no connection is opened.</summary>
    private static AppDbContext Model() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused;Database=unused").Options,
            new TestTenantProvider(Jurisdiction, Agency), new TestDomainEventDispatcher());

    [Fact]
    public void Every_column_of_the_event_and_of_what_a_submission_covers_of_the_item_is_in_the_form()
    {
        var (item, submitted) = TakenIn();
        var form = CustodyDigest.Canonical(submitted, item, CustodyDigest.CurrentVersion);
        using var db = Model();

        var events = db.Model.FindEntityType(typeof(EvidenceCustodyEvent))!;
        Assert.All(events.GetProperties(), p => Assert.True(HasField(form, p.Name), $"EvidenceCustodyEvent.{p.Name} is not in the digest's form."));

        string[] fixedOnTheItem =
        [
            nameof(EvidenceItem.TagNumber), nameof(EvidenceItem.PropertyItemId), nameof(EvidenceItem.OwnerType),
            nameof(EvidenceItem.OwnerId), nameof(EvidenceItem.ReportItemNumber),
        ];
        Assert.All(fixedOnTheItem, name => Assert.True(HasField(form, name), $"EvidenceItem.{name} is not in the submission's form."));
        var copy = db.Model.FindEntityType(typeof(EvidenceItem))!.FindNavigation(nameof(EvidenceItem.IntakeCopy))!.TargetEntityType;
        Assert.All(copy.GetProperties().Where(p => !p.IsShadowProperty()),
            p => Assert.True(HasField(form, "IntakeCopy." + p.Name), $"IntakeCopy.{p.Name} is not in the submission's form."));

        // Another kind's form covers the event alone.
        var accepted = item.Accept(new EvidencePlace(Guid.NewGuid(), "SHELF-1 Shelf", false, true), item.Package, sealIntact: true,
            new EvidenceAct(new EvidencePerson(Guid.NewGuid(), "Tech Marsh", null), Start.AddMinutes(3)));
        var acceptedForm = CustodyDigest.Canonical(accepted, item, CustodyDigest.CurrentVersion);
        Assert.False(HasField(acceptedForm, nameof(EvidenceItem.TagNumber)));
        Assert.True(HasField(acceptedForm, nameof(EvidenceCustodyEvent.NewCurrencyAmount)));
    }

    [Fact]
    public void Each_amount_and_weight_is_written_at_its_columns_scale()
    {
        using var db = Model();
        var events = db.Model.FindEntityType(typeof(EvidenceCustodyEvent))!;
        foreach (var name in new[] { nameof(EvidenceCustodyEvent.OldCurrencyAmount), nameof(EvidenceCustodyEvent.NewCurrencyAmount) })
            Assert.Equal(CustodyDigest.CurrencyScale, events.FindProperty(name)!.GetScale());
        foreach (var name in new[] { nameof(EvidenceCustodyEvent.OldGrossWeight), nameof(EvidenceCustodyEvent.NewGrossWeight) })
            Assert.Equal(CustodyDigest.WeightScale, events.FindProperty(name)!.GetScale());
        Assert.Equal(
            ["NewCurrencyAmount", "NewGrossWeight", "OldCurrencyAmount", "OldGrossWeight"],
            events.GetProperties().Where(p => p.ClrType == typeof(decimal?)).Select(p => p.Name).Order(StringComparer.Ordinal));

        var copy = db.Model.FindEntityType(typeof(EvidenceItem))!.FindNavigation(nameof(EvidenceItem.IntakeCopy))!.TargetEntityType;
        Assert.Equal(CustodyDigest.IntakeCopyBarrelLengthScale, copy.FindProperty(nameof(ReportPropertySnapshot.BarrelLength))!.GetScale());
        Assert.Equal([nameof(ReportPropertySnapshot.BarrelLength)], copy.GetProperties().Where(p => p.ClrType == typeof(decimal?)).Select(p => p.Name));

        // As written: the accepted amount 1250.5 is "1250.50", whatever scale the value in memory has.
        var (item, submitted) = TakenIn();
        foreach (var version in new[] { 1, CustodyDigest.CurrentVersion })
            Assert.Equal("1250.50", FieldValue(CustodyDigest.Canonical(submitted, item, version), nameof(EvidenceCustodyEvent.NewCurrencyAmount)));
    }

    [Fact]
    public void The_writer_gives_one_form_for_a_value_however_it_is_read_back()
    {
        static byte[] Form(Action<AuditCanonical.Writer> write)
        {
            var w = new AuditCanonical.Writer("test/v1");
            write(w);
            return w.ToArray();
        }

        // PostgreSQL reads 12.5 back as 12.50, SQLite as 12.5; a value is rounded as PostgreSQL rounds it to the column's scale.
        Assert.Equal(Form(w => w.Amount("A", 12.5m, 2)), Form(w => w.Amount("A", 12.50m, 2)));
        Assert.Equal(Form(w => w.Amount("A", 0.01m, 2)), Form(w => w.Amount("A", 0.005m, 2)));
        Assert.Equal(Form(w => w.Amount("A", 0m, 2)), Form(w => w.Amount("A", -0.00m, 2)));
        Assert.NotEqual(Form(w => w.Amount("A", 12.5m, 2)), Form(w => w.Amount("A", 12.51m, 2)));
        Assert.NotEqual(Form(w => w.Amount("A", 0m, 2)), Form(w => w.Amount("A", null, 2)));

        Assert.NotEqual(Form(w => w.Flag("F", true)), Form(w => w.Flag("F", false)));
        Assert.NotEqual(Form(w => w.Flag("F", false)), Form(w => w.Flag("F", null)));
        Assert.NotEqual(Form(w => w.Date("D", new DateOnly(2026, 12, 15))), Form(w => w.Date("D", new DateOnly(2026, 12, 16))));
        Assert.NotEqual(Form(w => w.Date("D", null)), Form(w => w.Text("D", null)));
        Assert.Equal("2026-12-15", FieldValue(Form(w => w.Date("D", new DateOnly(2026, 12, 15))), "D"));
    }

    [Fact]
    public void The_digest_is_the_custody_keys_hmac_of_the_form_of_its_version()
    {
        var (item, submitted) = TakenIn();
        var key = new AuditIntegrityKey(Guid.NewGuid(), Enumerable.Range(1, 32).Select(b => (byte)b).ToArray(), AuditKeyPurposes.Custody);
        var other = new AuditIntegrityKey(Guid.NewGuid(), Enumerable.Range(2, 32).Select(b => (byte)b).ToArray(), AuditKeyPurposes.Custody);

        var stamp = CustodyDigest.Stamp(key, submitted, item);
        Assert.Equal((key.Id, CustodyDigest.CurrentVersion), (stamp.KeyId, stamp.Version));
        Assert.True(key.Verifies(CustodyDigest.Canonical(submitted, item, CustodyDigest.CurrentVersion), stamp.Digest));
        Assert.NotEqual(stamp.Digest, CustodyDigest.Stamp(other, submitted, item).Digest);
        Assert.StartsWith(AuditCanonical.CustodyEventLabel, Encoding.UTF8.GetString(CustodyDigest.Canonical(submitted, item, 1)[4..]));
        Assert.StartsWith(AuditCanonical.CustodyEventLabelV2, Encoding.UTF8.GetString(CustodyDigest.Canonical(submitted, item, 2)[4..]));
        Assert.StartsWith(AuditCanonical.CustodyEventLabelV3, Encoding.UTF8.GetString(CustodyDigest.Canonical(submitted, item, 3)[4..]));
        Assert.StartsWith(AuditCanonical.CustodyEventLabelV4, Encoding.UTF8.GetString(CustodyDigest.Canonical(submitted, item, 4)[4..]));
        Assert.Throws<ArgumentOutOfRangeException>(() => CustodyDigest.Canonical(submitted, item, CustodyDigest.CurrentVersion + 1));

        // In a change row's payload, beside what the event's row already says, and read back as written.
        var payload = CustodyDigest.WithStamp("""{"CustodyEventId":"00000000-0000-0000-0000-000000000001","Sequence":1}""", stamp);
        Assert.Equal(stamp, CustodyDigest.Read(payload));
        Assert.Null(CustodyDigest.Read("""{"Sequence":1}"""));
        Assert.Null(CustodyDigest.Read("not json"));
    }

    /// <summary>
    /// A format version is frozen once an event is digested with it: these are their answers for a fixed submission and acceptance
    /// under a fixed key. A change to the form (a field moved, renamed or added, a writer changed) fails here; it is a new
    /// version, and events already digested keep theirs.
    /// </summary>
    [Fact]
    public void Version_1_gives_its_known_answers()
    {
        var (item, submitted, accepted, checkedOut) = Fixed();
        var (drugs, weighed) = FixedSubmission("EV-2026-000002", new Guid("abababab-cdcd-4efe-8a0a-bcbcbcbcbc02"),
            new PropertyItemDetails { PropertyDescriptionCode = "10", SerialNumberState = PropertySerialStates.None },
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.Drugs, EvidenceRetentionClasses.Drugs, null, null),
            new EvidencePackage(1, "BAG", "S-2", null, 12.5m, "g"));
        var (firearm, gun) = FixedSubmission("EV-2026-000003", new Guid("abababab-cdcd-4efe-8a0a-bcbcbcbcbc03"),
            new PropertyItemDetails { PropertyDescriptionCode = "13", SerialNumberState = PropertySerialStates.None, GunTypeCode = "P", BarrelLength = 4.5m },
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.Firearm, EvidenceRetentionClasses.Firearm, null, null),
            new EvidencePackage(1, "BOX", "S-3", null, null, null));

        Assert.Equal(KnownSubmitted, FixedKey.Mac(CustodyDigest.Canonical(submitted, item, 1)));
        Assert.Equal(KnownAccepted, FixedKey.Mac(CustodyDigest.Canonical(accepted, item, 1)));
        // A due date, an outside party with its person and reference.
        Assert.Equal(KnownCheckedOut, FixedKey.Mac(CustodyDigest.Canonical(checkedOut, item, 1)));
        // A weight at scale 3; a barrel length at scale 1 in the intake copy.
        Assert.Equal(KnownWeighed, FixedKey.Mac(CustodyDigest.Canonical(weighed, drugs, 1)));
        Assert.Equal(KnownFirearm, FixedKey.Mac(CustodyDigest.Canonical(gun, firearm, 1)));
    }

    /// <summary>Version 2: a submission, which covers the item too, and the two acts that fill its new columns.</summary>
    [Fact]
    public void Version_2_gives_its_known_answers()
    {
        var (item, submitted, accepted, _) = Fixed();
        var (other, taken, retained, destroyed) = FixedDisposals();

        Assert.Equal(("2028-02-29", "Incineration"), (FieldValue(CustodyDigest.Canonical(retained, other, 2), "ReviewOn"), FieldValue(CustodyDigest.Canonical(destroyed, other, 2), "DestructionMethodCode")));
        Assert.Equal(
            [KnownSubmitted2, KnownAccepted2, KnownTaken2, KnownRetained2, KnownDestroyed2],
            new[] { (submitted, item), (accepted, item), (taken, other), (retained, other), (destroyed, other) }.Select(e => FixedKey.Mac(CustodyDigest.Canonical(e.Item1, e.Item2, 2))));
    }

    /// <summary>Version 3: the same acts, the destruction with what whoever did it attested.</summary>
    [Fact]
    public void Version_3_gives_its_known_answers()
    {
        var (item, submitted, accepted, _) = Fixed();
        var (other, taken, retained, destroyed) = FixedDisposals(EvidenceAttestation.NotClaimed, EvidenceAttestation.NoObjectionReceived);

        Assert.Equal("NoObjectionReceived,NotClaimed", FieldValue(CustodyDigest.Canonical(destroyed, other, 3), "Attestations"));
        Assert.Null(FieldValue(CustodyDigest.Canonical(retained, other, 3), "Attestations"));
        Assert.Equal(
            [KnownSubmitted3, KnownAccepted3, KnownTaken3, KnownRetained3, KnownDestroyed3],
            new[] { (submitted, item), (accepted, item), (taken, other), (retained, other), (destroyed, other) }.Select(e => FixedKey.Mac(CustodyDigest.Canonical(e.Item1, e.Item2, 3))));
    }

    /// <summary>Version 4: the same acts, and one that gives an item back to its owner's brother.</summary>
    [Fact]
    public void Version_4_gives_its_known_answers()
    {
        var (item, submitted, accepted, _) = Fixed();
        var (other, taken, retained, destroyed) = FixedDisposals(EvidenceAttestation.NotClaimed, EvidenceAttestation.NoObjectionReceived);
        var (coat, returned) = FixedReturn();

        var form = CustodyDigest.Canonical(returned, coat, 4);
        Assert.Equal(("Brooks, Hannah", "Theo Brooks", "Passport", "StolenCheckMade"),
            (FieldValue(form, "RecipientName"), FieldValue(form, "ReceivedByName"), FieldValue(form, "IdentificationSeen"), FieldValue(form, "Attestations")));
        Assert.Null(FieldValue(CustodyDigest.Canonical(destroyed, other, 4), "RecipientName"));
        Assert.Equal(
            [KnownSubmitted4, KnownAccepted4, KnownTaken4, KnownRetained4, KnownDestroyed4, KnownReturned4],
            new[] { (submitted, item), (accepted, item), (taken, other), (retained, other), (destroyed, other), (returned, coat) }
                .Select(e => FixedKey.Mac(CustodyDigest.Canonical(e.Item1, e.Item2, 4))));
    }

    /// <summary>An item taken in, then given back, every id, time and value fixed.</summary>
    private static (EvidenceItem Item, EvidenceCustodyEvent Returned) FixedReturn()
    {
        var (coat, _) = FixedSubmission("EV-2026-000005", new Guid("abababab-cdcd-4efe-8a0a-bcbcbcbcbc05"),
            new PropertyItemDetails { PropertyDescriptionCode = "06", SerialNumberState = PropertySerialStates.None },
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.GeneralEvidence, EvidenceRetentionClasses.General, null, null),
            new EvidencePackage(1, "BAG", "S-5", null, null, null));
        var custodian = new EvidencePerson(new Guid("0a0a0a0a-0b0b-4c0c-8d0d-0e0e0e0e0e0e"), "Tech Marsh", null);
        coat.Accept(new EvidencePlace(new Guid("32323232-4242-4525-8626-727272727272"), "SHELF-1 Shelf", false, true), coat.Package, sealIntact: true,
            new EvidenceAct(custodian, Start.AddMinutes(3)));
        var returned = coat.CarryOut(new Guid("d1d1d1d1-e2e2-4f3f-8a4a-b5b5b5b5b5b6"), EvidenceDispositionKind.ReturnToOwner,
            new EvidenceDispositionTerms("Case over.", RecipientNameId: new Guid("c1c1c1c1-d2d2-4e3e-8f4f-a5a5a5a5a5a5")), null, null,
            new EvidenceAct(custodian, Start.AddMinutes(20)), [EvidenceAttestation.StolenCheckMade],
            new EvidenceRelease("Brooks, Hannah", EvidenceIdentification.Passport, "Theo Brooks"));
        Fix(returned, new Guid("e1e1e1e1-0000-4000-8000-000000000006"), coat.Id);
        return (coat, returned);
    }

    /// <summary>An item taken in, kept, then destroyed before a witness, every id, time and value fixed.</summary>
    private static (EvidenceItem Item, EvidenceCustodyEvent Taken, EvidenceCustodyEvent Retained, EvidenceCustodyEvent Destroyed) FixedDisposals(
        params EvidenceAttestation[] attested)
    {
        var (other, taken) = FixedSubmission("EV-2026-000004", new Guid("abababab-cdcd-4efe-8a0a-bcbcbcbcbc04"),
            new PropertyItemDetails { PropertyDescriptionCode = "07", SerialNumberState = PropertySerialStates.None },
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.GeneralEvidence, EvidenceRetentionClasses.General, null, null),
            new EvidencePackage(1, "BAG", "S-4", null, null, null));
        var custodian = new EvidencePerson(new Guid("0a0a0a0a-0b0b-4c0c-8d0d-0e0e0e0e0e0e"), "Tech Marsh", null);
        other.Accept(new EvidencePlace(new Guid("32323232-4242-4525-8626-727272727272"), "SHELF-1 Shelf", false, true), other.Package, sealIntact: true,
            new EvidenceAct(custodian, Start.AddMinutes(3)));
        var request = new Guid("d1d1d1d1-e2e2-4f3f-8a4a-b5b5b5b5b5b5");
        var retained = other.CarryOut(request, EvidenceDispositionKind.Retain, new EvidenceDispositionTerms("Civil suit.", ReviewOn: new DateOnly(2028, 2, 29)), null, null,
            new EvidenceAct(custodian, Start.AddMinutes(20)));
        Fix(retained, new Guid("e1e1e1e1-0000-4000-8000-000000000004"), other.Id);
        var destroyed = other.CarryOut(request, EvidenceDispositionKind.Destroy, new EvidenceDispositionTerms("Case over.", DestructionMethodCode: "Incineration"), null,
            new EvidencePerson(new Guid("0b0b0b0b-0c0c-4d0d-8e0e-0f0f0f0f0f0f"), "Officer Wade", null), new EvidenceAct(custodian, Start.AddMinutes(30)), attested);
        Fix(destroyed, new Guid("e1e1e1e1-0000-4000-8000-000000000005"), other.Id);
        return (other, taken, retained, destroyed);
    }

    private static readonly AuditIntegrityKey FixedKey = new(new Guid("0d1c2b3a-4958-4677-8695-a4b3c2d1e0f9"),
        Enumerable.Range(1, 32).Select(b => (byte)b).ToArray(), AuditKeyPurposes.Custody);

    private const string KnownSubmitted = "1c86e2576c0bbc419c09df0a43662a5223a427f9ed011bb203a1aedce51150cb";
    private const string KnownAccepted = "139f00d2a83b5de84f60081fce77a8b04da614c412814a5399b28762e7139151";
    private const string KnownCheckedOut = "b638af382cf60c49d894fd2721489299525d4d1b5bcbb207acd5878b763326f7";
    private const string KnownWeighed = "ed4714031d2f913ab8305c34631f2aa4a99e6253d6b726453e104d35e89f7aff";
    private const string KnownFirearm = "386a33d73e23fe0e300a246c4c1426126b35817d295b34acfe37484532051ada";

    private const string KnownSubmitted2 = "0d521bfde5f45296fca25af3690ea0b752f2867e16adb89b5c3b85a70a2ef178";
    private const string KnownAccepted2 = "619003de4cf2fc5e10b58a42b6f8527bb5231281d935c091d56099c59625d666";
    private const string KnownTaken2 = "0b7e9315b1492145c3e1d1ea7130e1a453c8bbcc33c4110f5ed38327c6c1231c";
    private const string KnownRetained2 = "5b1f5923031db6d05e3097ee9aaa3e2ac8af244641a335c7eae3cf4df92b4417";
    private const string KnownDestroyed2 = "8dd572bd610d3a726ba2621402612694d299d831a1b2e41324c30e4a48cc3964";

    private const string KnownSubmitted3 = "d725a257e71d744f5bd3c3a8971bdd8af8bd2d327f1b842b26325520f504e3c1";
    private const string KnownAccepted3 = "a526c5b41d3dff6ede179b698478519f6ad3a27747dbb526f9bfc559b3508786";
    private const string KnownTaken3 = "bd7e60995c3f0c46b4661bc05bbfade2d3f032771ead18e6df31973c89a15f78";
    private const string KnownRetained3 = "9a6768c63faab7b47f126c3fea217d4e2189ac3cdac083617a9193cc57f9c10d";
    private const string KnownDestroyed3 = "f317d5734a71be39a169db78ef231c111e777275efc51e430afc7f5e21b9b966";

    private const string KnownSubmitted4 = "4449a24827747542f84baaa554556c0e747eb9a0cbb84420b023e4f580f20071";
    private const string KnownAccepted4 = "fa67b49a0be42cc117430c22c6416db5b14f3d6b9c07b9f7f3448db455fba8e4";
    private const string KnownTaken4 = "92d4a6db6a0a56aecbc20cf86670307741cb4e949d86a011dc9002949d5b0e69";
    private const string KnownRetained4 = "fa12fcd31fa3ba4013ee95386cf3ca0be20e6bc102d89b84c724805f46350857";
    private const string KnownDestroyed4 = "72a24eae72af5f96d36fec8d93dbe52c661fe993e654451744ccc28db92dd108";
    private const string KnownReturned4 = "f2c25cb0442540788d8a767f8ded18e1768306b8581271097415788ebac60b55";

    private static readonly Guid FixedJurisdiction = new("11111111-2222-4333-8444-555555555555");
    private static readonly Guid FixedAgency = new("66666666-7777-4888-8999-aaaaaaaaaaaa");
    private static readonly EvidencePerson FixedOfficer = new(new Guid("01010101-0202-4303-8404-050505050505"), "Officer Quill", "QL-9");

    /// <summary>A currency item and its first three events (the third to an outside party), every id, time and value fixed.</summary>
    private static (EvidenceItem Item, EvidenceCustodyEvent Submitted, EvidenceCustodyEvent Accepted, EvidenceCustodyEvent CheckedOut) Fixed()
    {
        var custodian = new EvidencePerson(new Guid("0a0a0a0a-0b0b-4c0c-8d0d-0e0e0e0e0e0e"), "Tech Marsh", null);
        var itemId = new Guid("abababab-cdcd-4efe-8a0a-bcbcbcbcbcbc");
        var (item, submitted) = FixedSubmission("EV-2026-000001", itemId, new PropertyItemDetails
            {
                PropertyDescriptionCode = "20",
                SerialNumberState = PropertySerialStates.None,
                Description = "Cash in an envelope",
            },
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.Currency, EvidenceRetentionClasses.Currency, null, null),
            new EvidencePackage(1, "ENVELOPE", "S-1", 1250.5m, null, null));
        var accepted = item.Accept(new EvidencePlace(new Guid("32323232-4242-4525-8626-727272727272"), "SHELF-1 Shelf", false, true),
            item.Package with { CurrencyAmount = 1250.25m }, sealIntact: true, new EvidenceAct(custodian, Start.AddMinutes(3)));
        var checkedOut = item.CheckOut(new EvidenceOutsideParty("DPS-LAB", "Analyst Rowe", "AR-55"), "LAB", new DateOnly(2026, 12, 20),
            "LABREF-77", new EvidenceAct(custodian, Start.AddMinutes(10)));
        Fix(accepted, new Guid("e1e1e1e1-0000-4000-8000-000000000002"), itemId);
        Fix(checkedOut, new Guid("e1e1e1e1-0000-4000-8000-000000000003"), itemId);
        return (item, submitted, accepted, checkedOut);
    }

    /// <summary>An item taken into a fixed drop locker, with its id, its event's id and its intake copy's time fixed.</summary>
    private static (EvidenceItem Item, EvidenceCustodyEvent Submitted) FixedSubmission(
        string tag, Guid itemId, PropertyItemDetails details, EvidenceClassification classification, EvidencePackage package)
    {
        var copy = ReportPropertySnapshot.Of(new PropertyItem(FixedJurisdiction, FixedAgency, details), FixedOfficer.UserId);
        Set(copy, nameof(ReportPropertySnapshot.CopiedAtUtc), new DateTime(2026, 11, 30, 14, 59, 30, 123, DateTimeKind.Utc));
        var intake = new EvidenceIntake(FixedJurisdiction, FixedAgency, tag, new Guid("21212121-3434-4545-8656-787878787878"),
            InvolvementOwnerTypes.Incident, new Guid("9a9a9a9a-8b8b-4c7c-8d6d-5e5e5e5e5e5e"), 1, copy, classification,
            new EvidenceStateRules([], false, false), package, "Counted twice");
        var (item, submitted) = EvidenceItem.TakeIn(intake,
            EvidenceDropOff.IntoLocation(new EvidencePlace(new Guid("31313131-4141-4515-8616-717171717171"), "DROP-1 Locker", true, true)), null,
            new EvidenceAct(FixedOfficer, Start));
        Set(item, "Id", itemId, typeof(Modules.Records.Domain.Common.Primitives.Entity));
        Fix(submitted, new Guid("e1e1e1e1-0000-4000-8000-" + itemId.ToString()[^12..]), itemId);
        return (item, submitted);
    }

    private static void Fix(EvidenceCustodyEvent e, Guid id, Guid itemId)
    {
        Set(e, nameof(EvidenceCustodyEvent.Id), id);
        Set(e, nameof(EvidenceCustodyEvent.EvidenceItemId), itemId);
    }

    private static void Set(object target, string property, object value, Type? declaredOn = null) =>
        (declaredOn ?? target.GetType()).GetProperty(property)!.SetValue(target, value);

    /// <summary>A currency item taken into a drop locker: its item and its <c>Submitted</c> event.</summary>
    private static (EvidenceItem Item, EvidenceCustodyEvent Submitted) TakenIn()
    {
        var property = new PropertyItem(Jurisdiction, Agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "20",
            SerialNumberState = PropertySerialStates.None,
            Description = "Cash in an envelope",
        });
        var intake = new EvidenceIntake(Jurisdiction, Agency, "EV-2026-000001", property.Id, InvolvementOwnerTypes.Incident, Guid.NewGuid(), 1,
            ReportPropertySnapshot.Of(property, Officer.UserId),
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.Currency, EvidenceRetentionClasses.Currency, null, null),
            new EvidenceStateRules([], false, false),
            new EvidencePackage(1, "ENVELOPE", "S-1", 1250.5m, null, null),
            "Counted twice");
        return EvidenceItem.TakeIn(intake, EvidenceDropOff.IntoLocation(new EvidencePlace(Guid.NewGuid(), "DROP-1 Locker", true, true)), null,
            new EvidenceAct(Officer, Start));
    }

    /// <summary>Whether the form has a field of this name: its length, then its name, then a type byte.</summary>
    private static bool HasField(byte[] form, string name) => FieldAt(form, name) >= 0;

    /// <summary>A field's value as text, or null when the field is null.</summary>
    private static string? FieldValue(byte[] form, string name)
    {
        var at = FieldAt(form, name);
        Assert.True(at >= 0, $"No field {name}.");
        if (form[at + 1] == 0)
            return null;
        var length = BinaryPrimitives.ReadInt32BigEndian(form.AsSpan(at + 2, 4));
        return Encoding.UTF8.GetString(form, at + 6, length);
    }

    /// <summary>Where the field's type byte is, or -1.</summary>
    private static int FieldAt(byte[] form, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        var prefix = new byte[4 + bytes.Length];
        BinaryPrimitives.WriteInt32BigEndian(prefix, bytes.Length);
        bytes.CopyTo(prefix, 4);
        var at = form.AsSpan().IndexOf(prefix);
        return at < 0 ? -1 : at + prefix.Length;
    }
}
