using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests;

/// <summary>A citation that carries everything <see cref="CitationIssueRequirements"/> asks for.</summary>
internal static class CitationIssueTestData
{
    public static CitationIssueFacts CompleteFacts(DateTime issueDate) => new(
        HasDefendantName: true,
        HasDefendantAddress: true,
        HasOffense: true,
        HasOffenseLocation: true,
        HasOfficerName: true,
        HasCourtAddress: true,
        CourtAppearanceDateTime: issueDate.Date.AddDays(30).AddHours(9),
        HasViolationStatute: true,
        HasOfficerIdentifier: true,
        HasOfficerUnit: true,
        HasDefendantDateOfBirth: true,
        HasDriversLicense: true,
        HasVehiclePlate: true,
        HasDefendantSignature: true,
        HasDefendantRaceOrEthnicity: true,
        HasDefendantRaceOrEthnicityStated: true);

    /// <summary>Gives the citation a court and issues it with complete facts under the default policy.</summary>
    public static void IssueComplete(this Citation citation, IModificationContext context)
    {
        // Issuing needs the citation's lock (1.25 slice C).
        if (!citation.IsLocked)
            citation.AcquireLock(context, TimeSpan.FromMinutes(15));
        if (citation.CourtId is null)
            citation.UpdateDetails(citation.Description, citation.IssueDate, Guid.NewGuid(), citation.CitationNum, citation.DefendantNameId, context);

        citation.Issue(context, CompleteFacts(citation.IssueDate), CitationIssuePolicy.Default);
    }
}
