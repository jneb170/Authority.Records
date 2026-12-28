using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// The pending-review freeze (roadmap 1.1) is enforced at save time for a fixed list of incident child types.
/// A table added later that points at an incident must be either covered or listed here as not part of the
/// report, so it cannot slip past the freeze unnoticed.
/// </summary>
public sealed class ReviewFreezeCoverageTests
{
    /// <summary>Types that name an incident but are not what the report says, each with the reason.</summary>
    private static readonly Dictionary<Type, string> NotReportContent = new()
    {
        [typeof(IncidentReview)] = "the review history itself, changed only by the review transition",
        [typeof(IncidentAmendment)] = "the amendment record itself (1.1 PR 3), opened with the lock and stamped by the freeze",
        [typeof(IncidentContributor)] = "written by the freeze, a record of who changed the report",
        [typeof(IncidentReopenRequest)] = "a request to reopen the closed report (1.1 PR 8), changed only by its own steps; its approval is a reopen",
        [typeof(IncidentRecordsCheck)] = "Records' own check of the approved report (post-MVP item 14), a row beside it: checking it, sending it back and the officer's answer never change what it says, its review state, its lock or its version",
        [typeof(Case)] = "the investigation of the report, a separate aggregate with its own approvals",
        [typeof(CaseActivity)] = "part of the case, not the report",
        [typeof(CaseTask)] = "part of the case, not the report",
        [typeof(CaseSolvabilityAssessment)] = "part of the case, not the report",
        [typeof(CaseFiling)] = "part of the case, not the report",
        [typeof(CaseFilingPacket)] = "part of the case, not the report",
        [typeof(CaseFilingExport)] = "part of the case, not the report",
        [typeof(MugshotLink)] = "owned by a name or an arrest only (MugshotOwnerTypes has no incident)",
        [typeof(VictimPseudonym)] = "a victim protection recorded from the victim's form (CCP ch. 58, roadmap 1.19), not what the report says; it must be recordable while a report waits for review",
        [typeof(ProtectionOrder)] = "a court's order the agency received, its own record: naming the incident it arose from never changes the report (roadmap 1.18)",
        [typeof(Warrant)] = "a court's warrant the agency holds for service, its own record: naming the incident it came from never changes the report (roadmap 1.16)",
        [typeof(Modules.Records.Domain.Entities.Evidence.EvidenceItem)] = "the agency's custody of an item on the report, its own record (roadmap 1.11, D1): taking it in and every custody act never change what the report says, and the property room's work goes on while a report waits for review",
        [typeof(Modules.Records.Domain.Entities.Interfaces.CallIncidentLink)] = "which call for service the report was started from, or was linked to once written (roadmap 1G.0, D12), and never changed: the call is dispatch's record, not what the report says",
        [typeof(Modules.Records.Domain.Entities.Evidence.DigitalEvidenceReference)] = "names a recording another system holds (roadmap 1.11, D22), its own record: footage is often exported after the report is written, so it is added or withdrawn while the report waits for review (owner, 22 December 2026) and once it is approved",
        [typeof(Modules.Records.Domain.Entities.Evidence.EvidenceHold)] = "why the agency keeps the report's evidence, its own record (roadmap 1.11, D11): a hold is placed and lifted whatever state the report is in, and never changes what it says",
        [typeof(Modules.Records.Domain.Entities.Evidence.EvidenceHoldRelease)] = "that a hold was lifted, or that a report no longer holds its evidence (roadmap 1.11, D11), its own record, as the hold is",
        // The report facts (roadmap 1.21, D33) are copies, written from the records by the fact builder as read models are.
        [typeof(Modules.Records.Application.Reports.Facts.IncidentFact)] = "a report fact: a copy of the incident, written by the fact builder, never by a user",
        [typeof(Modules.Records.Application.Reports.Facts.OffenseFact)] = "a report fact: a copy of the incident's offenses, written by the fact builder",
        [typeof(Modules.Records.Application.Reports.Facts.VictimFact)] = "a report fact: a copy of the incident's victims, written by the fact builder",
        [typeof(Modules.Records.Application.Reports.Facts.ClearanceFact)] = "a report fact: a copy of who cleared the incident, written by the fact builder",
        [typeof(Modules.Records.Application.Reports.Facts.CaseFact)] = "a report fact: a copy of the incident's case, written by the fact builder",
        [typeof(ArrestAffidavitFile)] = "the kept PDF of an arrest's affidavit, which names the incident it was printed for (post-MVP item 12, PR 2): written by the print, never part of the report",
        [typeof(Modules.Records.Domain.Entities.Areas.ReportAreaStamp)] = "which beat and district the report was in, worked out from its place and day (roadmap 1.12, D19), never by a user: it follows a corrected location or a re-derive whatever state the report is in, and never changes what it says",
        [typeof(Modules.Records.Domain.Entities.Areas.ReportAreaStampHistory)] = "what an area said before a re-derive changed it (roadmap 1.12, D22), written with it",
    };

    [Fact]
    public void Every_type_that_points_at_an_incident_is_covered_or_explained()
    {
        using var factory = new SqliteTestDbContextFactory(Guid.NewGuid());
        using var db = factory.CreateContext();

        var pointing = db.Model.GetEntityTypes()
            .Where(t => !t.ClrType.Name.EndsWith("ReadModel", StringComparison.Ordinal))
            .Where(t => t.ClrType != typeof(Incident))
            .Where(t => t.GetProperties().Any(p => p.Name is "IncidentId" or "PrimaryIncidentId")
                        || t.GetForeignKeys().Any(fk => fk.PrincipalEntityType.ClrType == typeof(Incident))
                        || (t.FindProperty("OwnerType") is not null && t.FindProperty("OwnerId") is not null))
            .Select(t => t.ClrType)
            .Distinct()
            .ToList();

        var unexplained = pointing
            .Where(t => !IncidentReviewFreeze.CoveredChildTypes.Any(c => c.IsAssignableFrom(t)) && !NotReportContent.ContainsKey(t))
            .Select(t => t.Name)
            .ToList();

        Assert.True(unexplained.Count == 0,
            "These types point at an incident but the review freeze neither covers nor exempts them: " + string.Join(", ", unexplained));
    }

    /// <summary>Types that name an arrest but are not what the arrest report says (roadmap 1.1 PR 7), each with the reason.</summary>
    private static readonly Dictionary<Type, string> NotArrestContent = new()
    {
        [typeof(ArrestReview)] = "the review history itself, changed only by the review transition",
        [typeof(ArrestContributor)] = "written by the freeze, a record of who changed the arrest",
        [typeof(ArrestTracking)] = "the booking and state numbers, typed from the jail's or the Livescan station's paper after the report is approved or closed (post-MVP item 5, D4): no part of what the report says",
        [typeof(ArrestCustody)] = "what became of the person, known from the jail hours after the report and corrected as it changes (post-MVP item 5, D12): no part of what the report says",
        [typeof(ArrestAffidavit)] = "the probable cause affidavit, written and sworn while the report waits for review and after it is approved: the magistrate's clock does not stop for a review (post-MVP item 12, PR 2)",
        [typeof(ArrestAffidavitFile)] = "the kept PDF of an affidavit's print, written by the print itself",
        [typeof(ArrestAmendment)] = "who took the approved arrest for editing and why (#501), opened with its lock and noted by the freeze",
        [typeof(CaseFiling)] = "part of the case, which names the arrests it files, not the arrest report",
        [typeof(ProtectionOrder)] = "a court's order the agency received, its own record: naming a record it arose from never changes that record (roadmap 1.18)",
        [typeof(VictimPseudonym)] = "a victim protection recorded on an incident (CCP ch. 58, roadmap 1.19), never on an arrest",
        [typeof(WarrantService)] = "a warrant's service, its own record: naming the arrest that served it never changes the arrest (roadmap 1.16)",
        [typeof(Modules.Records.Domain.Entities.Evidence.EvidenceItem)] = "the agency's custody of an item on the arrest report, its own record (roadmap 1.11, D1): custody acts never change what the arrest says",
        [typeof(Modules.Records.Domain.Entities.Evidence.EvidenceHold)] = "why the agency keeps the arrest's evidence, its own record (roadmap 1.11, D11): it never changes what the arrest says",
        [typeof(Modules.Records.Domain.Entities.Evidence.EvidenceHoldRelease)] = "that a hold was lifted, or that the arrest no longer holds its evidence (roadmap 1.11, D11), its own record, as the hold is",
        [typeof(Modules.Records.Application.Reports.Facts.ArrestFact)] = "a report fact: a copy of the arrest, written by the fact builder, never by a user",
        [typeof(Modules.Records.Application.Reports.Facts.ArrestChargeFact)] = "a report fact: a copy of the arrest's charges, written by the fact builder",
        [typeof(Modules.Records.Domain.Entities.Areas.ReportAreaStamp)] = "which beat and district the arrest was in, worked out from its place and day (roadmap 1.12, D19), never by a user: it never changes what the arrest says",
        [typeof(Modules.Records.Domain.Entities.Areas.ReportAreaStampHistory)] = "what an area said before a re-derive changed it (roadmap 1.12, D22), written with it",
    };

    [Fact]
    public void Every_type_that_points_at_an_arrest_is_covered_or_explained()
    {
        using var factory = new SqliteTestDbContextFactory(Guid.NewGuid());
        using var db = factory.CreateContext();

        var pointing = db.Model.GetEntityTypes()
            .Where(t => !t.ClrType.Name.EndsWith("ReadModel", StringComparison.Ordinal))
            .Where(t => t.ClrType != typeof(Arrest))
            .Where(t => t.GetProperties().Any(p => p.Name is "ArrestId")
                        || t.GetForeignKeys().Any(fk => fk.PrincipalEntityType.ClrType == typeof(Arrest))
                        || (t.FindProperty("OwnerType") is not null && t.FindProperty("OwnerId") is not null))
            .Select(t => t.ClrType)
            .Distinct()
            .ToList();

        var unexplained = pointing
            .Where(t => !ArrestReviewFreeze.CoveredChildTypes.Any(c => c.IsAssignableFrom(t)) && !NotArrestContent.ContainsKey(t))
            .Select(t => t.Name)
            .ToList();

        // And no reason is kept for a type that no longer points at an arrest.
        Assert.Empty(NotArrestContent.Keys.Where(t => !pointing.Contains(t)).Select(t => t.Name));
        Assert.True(unexplained.Count == 0,
            "These types point at an arrest but the arrest review freeze neither covers nor exempts them: " + string.Join(", ", unexplained));
    }
}
