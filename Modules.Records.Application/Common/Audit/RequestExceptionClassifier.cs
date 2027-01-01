using System.Text.RegularExpressions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Locations.Commands;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Classifies how a request ended, for the audit row's outcome (roadmap 1.4, D22). <c>ApiProblems</c> shares
/// <see cref="IsNotFound"/>, so the audit and the HTTP API agree on what a "not found" is.
/// </summary>
public static partial class RequestExceptionClassifier
{
    /// <summary>The outcome for a request that threw <paramref name="exception"/>.</summary>
    public static string Classify(Exception exception) => exception switch
    {
        UnauthorizedAccessException or SessionLockedException or ReauthenticationRequiredException => AuditOutcomes.Denied,
        OperationCanceledException => AuditOutcomes.Cancelled,
        DbUpdateConcurrencyException => AuditOutcomes.Conflict,
        ValidationException or DomainException or PossibleDuplicateNameException or PossibleDuplicatePropertyException
            or PossibleDuplicateVehicleException or PossibleDuplicateLocationException
            or Incidents.Commands.StartReport.ReportPossibleDuplicatesException or Incidents.Commands.StartReport.ReportAlreadyStartedException
            or DemoLimitExceededException or AuditLookupLimitExceededException
            or Charges.Commands.ImportDpsOffenseCodes.DpsOffenseCodeFileException => AuditOutcomes.Rejected,
        InvalidOperationException invalid when IsOurs(invalid) && IsNotFound(invalid.Message) => AuditOutcomes.NotFound,
        InvalidOperationException invalid when IsOurs(invalid) => AuditOutcomes.Rejected,
        _ => AuditOutcomes.Failed,
    };

    /// <summary>
    /// The codes worth keeping about a failure, never its message: validation and domain messages can quote what the
    /// user typed, which may be an identifier (CJIS AU-3(3)).
    /// </summary>
    public static object Describe(Exception exception) => exception switch
    {
        ValidationException validation => new
        {
            Error = exception.GetType().Name,
            Errors = validation.Errors.Select(e => new { PropertyName = CustodyRefusals.Kept(e.PropertyName), e.ErrorCode }).Take(20).ToArray(),
        },
        // A refused batch of custody acts (roadmap 1.11, D9): the batch's code and each rule's code, never a message or a tag.
        Evidence.Items.EvidenceBatchRefusedException batch => RefusedBatch(batch.Refusals.Select(r => r.Code)),
        DomainException { Code: EvidenceDispositionCodes.Order } => RefusedBatch([EvidenceDispositionCodes.Order]),
        // The trail names the order beside it, and does not say that evidence is in custody on one of its records (3.3, D21), nor by asking of evidence that the order takes something away.
        DomainException { Code: CourtOrderRegister.CarryOutCourtOrderHandler.EvidenceUnansweredCode or CourtOrderRegister.CarryOutCourtOrderHandler.EvidenceStillHeldCode } =>
            new { Error = exception.GetType().Name, Code = CourtOrderRegister.CarryOutCourtOrderHandler.CannotFinishCode },
        // Nor that the register has forgotten whom the order was about, which not every kind of order ends in (3.3, D25 and D28), nor that an item was named in what was answered of evidence.
        DomainException { Code: CourtOrders.ReducedCode or CourtOrders.EvidenceAnswerCode } => new { Error = exception.GetType().Name, Code = "court-order.status" },
        DomainException domain => new { Error = exception.GetType().Name, Code = CustodyRefusals.Kept(domain.Code) },
        // A file not served (roadmap 1.8): why, as a fixed code, so a pending scan is told apart from a kind only downloaded.
        Attachments.AttachmentUnavailableException unavailable => new { Error = exception.GetType().Name, unavailable.Reason },
        _ => new { Error = exception.GetType().Name },
    };

    /// <summary>
    /// A refused batch of evidence. The trail names the items beside it, and never says that an order of the register is, or was thought to be,
    /// the basis of their disposition (3.3, D21): that is kept as the refusal of an item on hold, which many a disposition ends in.
    /// </summary>
    private static object RefusedBatch(IEnumerable<string> codes) => new
    {
        Error = nameof(Evidence.Items.EvidenceBatchRefusedException),
        Code = Evidence.Items.EvidenceBatchRefusedException.RefusedCode,
        Codes = codes.Select(c => c == EvidenceDispositionCodes.Order ? EvidenceDispositionCodes.OnHold : c).Distinct(StringComparer.Ordinal).Take(20).ToArray(),
    };

    /// <summary>"Incident not found.", "Incident record not found.", "Property item not found.", "Protection order not found.", "Court order record not found.", "Issued output not found.", a vehicle's "Person link not found." and "Status entry not found.", "Evidence location record not found.", "Evidence item record not found.", "Evidence inventory record not found.", "Evidence hold record not found.", "Evidence disposition record not found.", "Digital evidence reference not found." and "Field contact not found.", an agency's "Area layer not found." and "Area version not found.", "Separation rule not found." (an agency's pair of permissions kept apart), "Picklist item not found." (an item of another agency's list included), "Role assignment not found." (another agency's included): the record is gone or out of reach.</summary>
    /// <remarks>Not "One or more charges were not found.", which is about the request, not the record addressed.</remarks>
    public static bool IsNotFound(string message) => NotFoundMessage().IsMatch(message);

    /// <summary>The record type a "not found" message names, lower case ("name"), or empty.</summary>
    public static string NotFoundRecordType(string message) =>
        NotFoundMessage().Match(message).Groups["what"].Value.ToLowerInvariant();

    /// <summary>Thrown by this application's own code, so its message is ours to show and to classify.</summary>
    public static bool IsOurs(Exception exception) =>
        exception.TargetSite?.DeclaringType?.Assembly.GetName().Name?.StartsWith("Modules.Records.", StringComparison.Ordinal) == true;

    [GeneratedRegex(@"^(?<what>Property item|Protection order|Court order|Saved report|Code group|Narrative template|Prepared output|Issued output|Person link|Status entry|Evidence location|Evidence item|Evidence inventory|Evidence hold|Evidence disposition|Digital evidence reference|Field contact|Separation rule|Picklist item|Added field|Area layer|Area version|Hazard note|Role assignment|Charge search line|Entry type|Cost statement|\w+)( record)? not found\.$", RegexOptions.CultureInvariant)]
    private static partial Regex NotFoundMessage();
}
