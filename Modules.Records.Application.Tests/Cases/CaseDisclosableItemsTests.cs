using Modules.Records.Application.Cases.Filing;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Cases;

/// <summary>
/// The fingerprint that says whether an activity-log entry has changed since it was sent to the
/// prosecutor. It is stored on the filing and compared later, so it must not depend on anything
/// that is not the entry's content.
/// </summary>
public sealed class CaseDisclosableItemsTests
{
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid Detective = Guid.NewGuid();

    private static Case OpenCase(DateTime nowUtc)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Burglary of a business", CFSNum = "" },
        });
        incident.Open(new Context(Sergeant), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));

        var opened = CaseFactory.Open(incident, Sergeant, nowUtc);
        opened.Assign(Detective, unitId: null, reason: null, Sergeant, nowUtc);
        return opened;
    }

    private sealed class Context(Guid userId) : IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Utc)]
    public void AnActivitysFingerprint_DoesNotDependOnTheKindOfItsTimes(DateTimeKind kind)
    {
        // Before DateTimeKindConvention (roadmap 1.6D) an entry read from the database had times of kind
        // Unspecified; now they are Utc. A fingerprint stored then must still match the same entry now.
        var performed = new DateTime(2026, 11, 20, 15, 0, 0, DateTimeKind.Unspecified).AddTicks(1234567);
        var struck = performed.AddHours(2);
        var now = DateTime.SpecifyKind(performed.AddDays(1), DateTimeKind.Utc);
        var caseRecord = OpenCase(now);

        var asStored = caseRecord.LogActivity("Canvass", performed, "Spoke to the neighbours.", null, Detective, now);
        var asRead = caseRecord.LogActivity("Canvass", DateTime.SpecifyKind(performed, kind), "Spoke to the neighbours.", null, Detective, now);

        Assert.Equal(CaseDisclosableItems.ActivityFingerprint(asStored), CaseDisclosableItems.ActivityFingerprint(asRead));

        asStored.Strike("Entered on the wrong case.", Sergeant, struck);
        asRead.Strike("Entered on the wrong case.", Sergeant, DateTime.SpecifyKind(struck, kind));

        Assert.Equal(CaseDisclosableItems.ActivityFingerprint(asStored), CaseDisclosableItems.ActivityFingerprint(asRead));
    }

    [Fact]
    public void AnActivitysFingerprint_ChangesWhenItsTimeDoes()
    {
        var performed = new DateTime(2026, 11, 20, 15, 0, 0, DateTimeKind.Utc);
        var now = performed.AddDays(1);
        var caseRecord = OpenCase(now);

        var first = caseRecord.LogActivity("Canvass", performed, "Spoke to the neighbours.", null, Detective, now);
        var later = caseRecord.LogActivity("Canvass", performed.AddMinutes(1), "Spoke to the neighbours.", null, Detective, now);

        Assert.NotEqual(CaseDisclosableItems.ActivityFingerprint(first), CaseDisclosableItems.ActivityFingerprint(later));
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Utc)]
    public void AnActivitysFingerprint_IsTheOneFilingsAlreadyStore(DateTimeKind kind)
    {
        // Filings made before roadmap 1.6D store fingerprints computed like this: the times in the
        // round-trip format of a DateTime of kind Unspecified, which has no trailing "Z". This test
        // works that value out for itself, so a change to how the fingerprint formats a time (writing
        // the "Z", say) fails here even if it treats every kind alike. Such a change would show every
        // activity already sent to a prosecutor as changed since it was sent.
        var performed = new DateTime(2026, 11, 20, 15, 0, 0, DateTimeKind.Unspecified).AddTicks(1234567);
        var now = DateTime.SpecifyKind(performed.AddDays(1), DateTimeKind.Utc);
        var caseRecord = OpenCase(now);

        var activity = caseRecord.LogActivity(
            "Canvass", DateTime.SpecifyKind(performed, kind), "Spoke to the neighbours.", null, Detective, now);

        var asStoredOnFilings = HashAsFilingsDo(
            "A",
            "Canvass",
            "2026-11-20T15:00:00.1234567",
            Detective.ToString(),
            "Spoke to the neighbours.",
            string.Empty,
            string.Empty,
            string.Empty);

        Assert.Equal(asStoredOnFilings, CaseDisclosableItems.ActivityFingerprint(activity));
    }

    [Fact]
    public void AFilesFingerprint_IsItsBytesItsTypeAndItsTitle_AndNothingElse()
    {
        // Roadmap 1.8, D26: what the prosecutor was sent and told of it. Its description is not in a packet, so a new one sends nothing again.
        static Attachment File(string title = "Front door", string? type = "ScenePhotograph", char hash = 'a', string? description = null, string name = "door.jpg") =>
            new AttachmentFactory().Create(Guid.NewGuid(), Guid.NewGuid(), AttachmentOwnerTypes.Incident, Guid.NewGuid(), 1,
                new AttachmentDetails(type, title, description, null),
                new AttachmentFile(name, "image/jpeg", 2_048, new string(hash, 64)), AttachmentScanStatuses.NotScanned, Detective);

        var sent = CaseDisclosableItems.AttachmentFingerprint(File());

        Assert.Equal(HashAsFilingsDo("F", new string('a', 64), "ScenePhotograph", "Front door"), sent);
        Assert.Equal(sent, CaseDisclosableItems.AttachmentFingerprint(File(description: "From the porch", name: "IMG_0001.jpg")));
        Assert.All(new[] { File(title: "Back door"), File(type: null), File(hash: 'b') },
            changed => Assert.NotEqual(sent, CaseDisclosableItems.AttachmentFingerprint(changed)));
    }

    [Theory]
    [InlineData(1, null, null, true)] // a supplement written since
    [InlineData(-1, null, null, false)] // a narrative the filing had, changed since
    [InlineData(null, 1, 2, true)] // work done and logged since
    [InlineData(null, -2, 1, false)] // work done before the filing and logged after it
    [InlineData(null, -2, -1, false)] // an entry the filing had, struck since
    [InlineData(1, -2, 1, false)] // one that was not is enough
    public void ASupplement_IsOfWhatWasAcquiredSince_OnlyWhenAllOfItWas(int? writtenHours, int? performedHours, int? loggedHours, bool allSince)
    {
        var filed = new DateTime(2026, 11, 20, 15, 0, 0, DateTimeKind.Utc);
        var narratives = writtenHours is { } written
            ? new[] { new DisclosableNarrative(Guid.NewGuid(), 1, "Supplement", "Text.", filed.AddHours(written), Detective, null, "f") }
            : [];
        var activities = performedHours is { } performed
            ? new[] { new DisclosableActivity(OpenCase(filed.AddDays(-3)).LogActivity(
                "Canvass", filed.AddHours(performed), "Spoke to the neighbours.", null, Detective, filed.AddHours(loggedHours!.Value)), "f") }
            : [];

        var said = new CaseDisclosableSet(narratives, activities, []).SinceFiling(filed, new HashSet<string>(), "Agency", "filing 1 of case 26-000001");

        Assert.Equal(
            allSince
                ? "discovered or acquired by Agency after filing 1 of case 26-000001"
                : "discovered, acquired or changed by Agency after filing 1 of case 26-000001, or were not in an earlier disclosure",
            said);
    }

    // CaseDisclosableItems.Hash, written out again on purpose: the stored fingerprints are data now.
    private static string HashAsFilingsDo(params string[] parts)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var part in parts)
            builder.Append(part.Length).Append(':').Append(part).Append('|');
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
    }
}
