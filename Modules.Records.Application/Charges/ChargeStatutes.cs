using System.Linq.Expressions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges;

/// <summary>
/// Whether a catalog row cites the statute it charges under: it has a section (<see cref="Charge.StatuteCitation"/>)
/// and is not one of the DPS list's generic Class C codes ("23999999 THEFT CLASS C"), whose statute column is
/// <see cref="DpsGenericStatuteCode"/> and section "CLASS C" because it stands for every Class C offense of its subject
/// (<c>Documents/dps/README.md</c>). A row with no section cites none: the demo seed's generic rows by UCR category
/// ("Burglary", Felony, degree per statute) and any agency row typed without one, such as an ordinance or a Class C
/// offense the agency did not cite, or with only a code ("PC").
/// <para>
/// One rule for every use: a citation prints and counts a charge's statute by it (<c>CitationChargeStatutes</c>), and
/// pickers list the rows that cite none after the others and say "no statute" on them (<c>SearchChargesHandler</c>,
/// <c>ChargeDto.CitesStatute</c>), and a record's charge list and prints say it for a generic code (<c>ChargeLabels.Statute</c>). Such rows stay valid choices.
/// </para>
/// </summary>
internal static class ChargeStatutes
{
    /// <summary>The DPS list's statute code on its generic Class C rows ("23999999 THEFT CLASS C" and so on).</summary>
    public const string DpsGenericStatuteCode = "X";

    /// <summary>Whether a row with this statute code and section cites a statute.</summary>
    public static bool Cites(string? statuteCode, string? statuteCitation) =>
        !string.IsNullOrWhiteSpace(statuteCitation) && statuteCode != DpsGenericStatuteCode;

    /// <summary>
    /// The same rule for a query. <see cref="Charge"/> stores its statute code upper-case, so the exact comparison gives
    /// the answer <see cref="Cites"/> gives.
    /// </summary>
    public static readonly Expression<Func<Charge, bool>> Cited =
        c => !string.IsNullOrWhiteSpace(c.StatuteCitation) && c.StatuteCode != DpsGenericStatuteCode;

    /// <summary>The rows <see cref="Cited"/> leaves out (EF Core keeps C# null semantics, so the two split every row).</summary>
    public static readonly Expression<Func<Charge, bool>> NotCited =
        Expression.Lambda<Func<Charge, bool>>(Expression.Not(Cited.Body), Cited.Parameters);
}
