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
        var form = CustodyDigest.Canonical(submitted, item, version: 1);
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
        var acceptedForm = CustodyDigest.Canonical(accepted, item, version: 1);
        Assert.False(HasField(acceptedForm, nameof(EvidenceItem.TagNumber)));
        Assert.True(HasField(acceptedForm, nameof(EvidenceCustodyEvent.NewCurrencyAmount)));
    }

    [Fact]
    public void Each_amount_and_weight_is_written_at_its_columns_scale()
    {
        using var db = Model();
        var events = db.Model.FindEntityType(typeof(EvidenceCustodyEvent))!;
        foreach (var name in new[] { nameof(EvidenceCustodyEvent.OldCurrencyAmount), nameof(EvidenceCustodyEvent.NewCurrencyAmount) })
            Assert.Equal(EvidencePackage.CurrencyScale, events.FindProperty(name)!.GetScale());
        foreach (var name in new[] { nameof(EvidenceCustodyEvent.OldGrossWeight), nameof(EvidenceCustodyEvent.NewGrossWeight) })
            Assert.Equal(EvidencePackage.WeightScale, events.FindProperty(name)!.GetScale());
        Assert.Equal(
            ["NewCurrencyAmount", "NewGrossWeight", "OldCurrencyAmount", "OldGrossWeight"],
            events.GetProperties().Where(p => p.ClrType == typeof(decimal?)).Select(p => p.Name).Order(StringComparer.Ordinal));

        var copy = db.Model.FindEntityType(typeof(EvidenceItem))!.FindNavigation(nameof(EvidenceItem.IntakeCopy))!.TargetEntityType;
        Assert.Equal(CustodyDigest.IntakeCopyBarrelLengthScale, copy.FindProperty(nameof(ReportPropertySnapshot.BarrelLength))!.GetScale());
        Assert.Equal([nameof(ReportPropertySnapshot.BarrelLength)], copy.GetProperties().Where(p => p.ClrType == typeof(decimal?)).Select(p => p.Name));

        // As written: the accepted amount 1250.5 is "1250.50", whatever scale the value in memory has.
        var (item, submitted) = TakenIn();
        Assert.Equal("1250.50", FieldValue(CustodyDigest.Canonical(submitted, item, version: 1), nameof(EvidenceCustodyEvent.NewCurrencyAmount)));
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
        Assert.Throws<ArgumentOutOfRangeException>(() => CustodyDigest.Canonical(submitted, item, 2));

        // In a change row's payload, beside what the event's row already says, and read back as written.
        var payload = CustodyDigest.WithStamp("""{"CustodyEventId":"00000000-0000-0000-0000-000000000001","Sequence":1}""", stamp);
        Assert.Equal(stamp, CustodyDigest.Read(payload));
        Assert.Null(CustodyDigest.Read("""{"Sequence":1}"""));
        Assert.Null(CustodyDigest.Read("not json"));
    }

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
