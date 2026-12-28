using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Arrests.Affidavits;

/// <summary>
/// Which closing words an agency's probable cause affidavits have (post-MVP item 12, PR 2): the oath everywhere, and the declaration
/// under penalty of perjury only where the state's law has one and the agency chose it (<see cref="ConfigurationKeys.AffidavitForm"/>).
/// </summary>
public static class AffidavitFormChoice
{
    /// <summary>The agency's setting as stored and resolved: null where the state has no declaration, so there is nothing to choose.</summary>
    public static async Task<string?> SettingAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.AffidavitForm);

    /// <summary>
    /// The form one document is printed with. The writer's own choice counts only where the agency's setting is the declaration: an
    /// agency on the oath, and every agency of a state without the form, prints the oath whatever a document says.
    /// </summary>
    /// <param name="setting">What <see cref="SettingAsync"/> gave.</param>
    /// <param name="ofDocument">The affidavit's own choice (<c>ArrestAffidavit.Form</c>), or null.</param>
    public static string For(string? setting, string? ofDocument) =>
        setting != AffidavitForms.Declaration ? AffidavitForms.Oath
        : ofDocument == AffidavitForms.Oath ? AffidavitForms.Oath
        : AffidavitForms.Declaration;

    /// <summary>True where the writer may choose the form for one document.</summary>
    public static bool WriterMayChoose(string? setting) => setting == AffidavitForms.Declaration;
}
