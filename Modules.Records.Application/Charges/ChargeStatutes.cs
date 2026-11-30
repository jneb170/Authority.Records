using System.Linq.Expressions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges;

/// <summary>
/// Whether a catalog row cites the statute it charges under. A row cites none when it records no statute (the demo
/// seed's generic rows by UCR category, such as "Burglary", Felony, degree per statute, and any agency row typed without
/// one, such as an ordinance or a Class C offense the agency did not cite), or when it is one of the DPS list's generic
/// Class C codes ("23999999 THEFT CLASS C"), whose statute column is <see cref="DpsGenericStatuteCode"/> and citation
/// "CLASS C" because it stands for every Class C offense of its subject (<c>Documents/dps/README.md</c>). Such rows stay
/// valid choices; pickers list them after the rows that cite a statute and say "no statute" (<c>SearchChargesHandler</c>,
/// <c>ChargeDto.CitesStatute</c>).
/// </summary>
internal static class ChargeStatutes
{
    /// <summary>The statute abbreviation the DPS offense code list gives its generic Class C codes.</summary>
    public const string DpsGenericStatuteCode = "X";

    /// <summary>
    /// Whether a row with these values cites a statute. The DPS marker counts on a row that carries a DPS offense
    /// code (every DPS list row, and an agency-defined row copied from one), where it is DPS's convention; on a row
    /// without one the statute is whatever the agency typed.
    /// </summary>
    public static bool Cites(string? statuteCode, string? statuteCitation, string? dpsOffenseCode) =>
        !(string.IsNullOrWhiteSpace(statuteCode) && string.IsNullOrWhiteSpace(statuteCitation))
        && !(!string.IsNullOrWhiteSpace(dpsOffenseCode) && statuteCode == DpsGenericStatuteCode);

    /// <summary>
    /// The same rule for a query. <see cref="Charge"/> stores a blank statute or DPS code as null and the statute
    /// code upper-case, so null checks and an exact comparison give the answer <see cref="Cites"/> gives.
    /// </summary>
    public static readonly Expression<Func<Charge, bool>> Cited =
        c => (c.StatuteCode != null || c.StatuteCitation != null)
             && !(c.DpsOffenseCode != null && c.StatuteCode == DpsGenericStatuteCode);

    /// <summary>The rows <see cref="Cited"/> leaves out (EF Core keeps C# null semantics, so the two split every row).</summary>
    public static readonly Expression<Func<Charge, bool>> NotCited =
        Expression.Lambda<Func<Charge, bool>>(Expression.Not(Cited.Body), Cited.Parameters);
}
