using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles;

/// <summary>
/// What each restricted-access permission (<see cref="RolePermissions.RestrictedAccess"/>) opens and why it is kept apart, in
/// plain words for the preview of a role (roadmap 1.3R, R7). A law is cited only where the agency's state profile has it on
/// file, so an agency outside Texas never reads a Texas statute.
/// </summary>
internal static class RestrictedAccessTexts
{
    private const string CourtOrders = "Court orders";
    private const string Evidence = "Evidence custody";
    private const string Release = "Release copies";
    private const string Retention = "Destroying old records";
    private const string Lookups = "State and national lookups";

    private static readonly IReadOnlyDictionary<string, (string Category, string Text)> Texts =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            [Permissions.RestrictedJuvenile] = ("Juvenile records",
                "Opens records about children to people who took no part in them. A child's records are kept under controls of their own, apart from adults'."),
            [Permissions.RestrictedSensitive] = ("Sensitive records", "Opens records marked Sensitive to people who took no part in them."),
            [Permissions.RestrictedInternal] = ("Internal records", "Opens records marked Internal, such as those about employees, to people who took no part in them."),
            [Permissions.RestrictedNondisclosure] = ("Records under an order of nondisclosure",
                "Opens records a court ordered restricted from the public, where the agency keeps them to holders of this permission."),
            [Permissions.RestrictedSealed] = ("Sealed records", "Opens records a court sealed, which are closed to everyone else in the agency."),
            [Permissions.RecordRestrict] = ("Who may see a record", "Decides who sees a record: marks it Sensitive or Internal, lifts the mark, and chooses who else may see it."),
            [Permissions.ProtectionOrderConfidential] = ("Protected people's contact details",
                "Opens where a protected person lives and can be reached, which the other party must not learn."),
            [Permissions.WarrantConfidential] = ("Sealed warrants", "Opens warrants kept from the rest of the agency until they are served."),
            [Permissions.ReleasePrepare] = (Release, "Decides what the public is given of a record and what is withheld."),
            [Permissions.ReleaseIssue] = (Release, "Sends a copy out of the agency, which cannot be recalled."),
            [Permissions.CourtOrderRead] = (CourtOrders, "Opens the register of court orders, which names people a court told the agency to forget or to shield."),
            [Permissions.CourtOrderWrite] = (CourtOrders, "Logs court orders and decides which records each covers."),
            [Permissions.CourtOrderConfirm] = (CourtOrders, "Confirms, as the second person, the records a court order covers."),
            [Permissions.CourtOrderCarryOut] = (CourtOrders, "Carries out a court order; records it removes cannot be brought back."),
            [Permissions.RetentionApprove] = (Retention,
                "Sets how long records are kept and approves the destruction of those whose time has passed, a duty kept apart from proposing it."),
            [Permissions.RetentionCarryOut] = (Retention, "Carries out an approved destruction; records it removes cannot be brought back."),
            [Permissions.ReportsOfficer] = ("Officers' figures", "Opens figures for each officer or investigator, which are personnel information."),
            [Permissions.ReportsPublic] = ("Public outputs", "Issues the media blotter and public statistics, which cannot be recalled."),
            [Permissions.EvidenceCustody] = (Evidence, "Handles evidence as its custodian, a duty kept apart from managing users."),
            [Permissions.EvidenceApproveDisposition] = (Evidence, "Approves the disposal of evidence, a duty kept apart from handling it."),
            [Permissions.EvidenceHold] = (Evidence, "Places and lifts the holds that keep evidence from being disposed of."),
            [Permissions.IncidentRecordsCheck] = ("Records' check of reports",
                "Marks approved reports as checked by Records or sends them back, a duty kept apart from managing users."),
            [Permissions.NibrsSubmit] = ("The NIBRS submission", "Opens a file with the reported data of every record of the month, juvenile, sensitive and internal ones included."),
            [Permissions.LookupRun] = (Lookups, "Asks the state and national criminal justice files about people and property, in the person's own name."),
            [Permissions.LookupHistory] = (Lookups, "Asks for criminal history, the most closely held of the state and national files, once it is offered."),
            [Permissions.LookupFile] = (Lookups, "Keeps an answer of the state and national files with a record."),
            [Permissions.LookupAnswers] = (Lookups, "Opens answers of the state and national files that were kept with a record."),
            [Permissions.LookupDisseminate] = (Lookups, "Prints answers of the state and national files and records who was given one."),
            [Permissions.LookupAudit] = (Lookups, "Shows who asked about whom, when and why."),
            [Permissions.LookupOperators] = (Lookups, "Decides who may ask the state and national files, a duty kept apart from managing users."),
            [Permissions.CallRemarks] = ("Dispatch remarks and callers", "Opens dispatch remarks, which can hold state and federal query results, and who called."),
        };

    /// <summary>The category <paramref name="permission"/> opens and why it is kept apart, for an agency in <paramref name="state"/>.</summary>
    public static (string Category, string Text) Of(string permission, StateProfile state)
    {
        // RoleGrantPreviewTests holds every restricted-access permission to a text of its own.
        var (category, text) = Texts.TryGetValue(permission, out var known)
            ? known
            : ("Restricted access", PermissionCatalog.Describe(permission).Description + ".");
        return permission == Permissions.RestrictedJuvenile && state.JuvenileRecordsAccessAuthority is { } authority
            ? (category, $"{text} ({authority})")
            : (category, text);
    }

    /// <summary>Whether <paramref name="permission"/> has a text of its own.</summary>
    internal static bool Has(string permission) => Texts.ContainsKey(permission);
}
