namespace Modules.Records.Domain.Common;

public enum NibrsOffenseGroup
{
    GroupA,
    GroupB,
}

/// <summary>A current NIBRS offense code (FBI NIBRS Technical Specification 2025.0).</summary>
/// <param name="FederalOnly">Collected from federal and tribal agencies only.</param>
public sealed record NibrsOffense(string Code, string Name, string CrimeAgainst, NibrsOffenseGroup Group, bool FederalOnly)
{
    public string GroupName => Group == NibrsOffenseGroup.GroupA ? "Group A" : "Group B";
}

/// <summary>
/// The current NIBRS offense codes. Retired codes (90A Bad Checks, 90E Drunkenness, 90H Peeping Tom,
/// 90I Runaway) are not listed, so a file that maps an offense to one of them is rejected.
/// Source: the nibrs-ucr-reporting skill, <c>references/offense-codes.md</c>.
/// </summary>
public static class NibrsOffenses
{
    public static readonly IReadOnlyList<NibrsOffense> All =
    [
        new("09A", "Murder & Nonnegligent Manslaughter", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("09B", "Negligent Manslaughter", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("09C", "Justifiable Homicide", "Not a Crime", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("100", "Kidnapping/Abduction", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("101", "Treason", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("103", "Espionage", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("11A", "Rape", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("11B", "Sodomy", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("11C", "Sexual Assault With An Object", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("11D", "Criminal Sexual Contact", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("120", "Robbery", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("13A", "Aggravated Assault", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("13B", "Simple Assault", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("13C", "Intimidation", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("200", "Arson", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("210", "Extortion/Blackmail", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("220", "Burglary/Breaking & Entering", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("23A", "Pocket-picking", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("23B", "Purse-snatching", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("23C", "Shoplifting", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("23D", "Theft From Building", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("23E", "Theft From Coin-Operated Machine or Device", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("23F", "Theft From Motor Vehicle", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("23G", "Theft of Motor Vehicle Parts or Accessories", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("23H", "All Other Larceny", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("240", "Motor Vehicle Theft", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("250", "Counterfeiting/Forgery", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("26A", "False Pretenses/Swindle/Confidence Game", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("26B", "Credit Card/Automated Teller Machine Fraud", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("26C", "Impersonation", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("26D", "Welfare Fraud", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("26E", "Wire Fraud", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("26F", "Identity Theft", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("26G", "Hacking/Computer Invasion", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("26H", "Money Laundering", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("270", "Embezzlement", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("280", "Stolen Property Offenses", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("290", "Destruction/Damage/Vandalism of Property", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("30A", "Illegal Entry into the United States", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("30B", "False Citizenship", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("30C", "Smuggling Aliens", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("30D", "Re-entry after Deportation", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("35A", "Drug/Narcotic Violations", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("35B", "Drug Equipment Violations", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("360", "Failure to Register as a Sex Offender", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("36A", "Incest", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("36B", "Statutory Rape", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("370", "Pornography/Obscene Material", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("39A", "Betting/Wagering", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("39B", "Operating/Promoting/Assisting Gambling", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("39C", "Gambling Equipment Violations", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("39D", "Sports Tampering", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("40A", "Prostitution", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("40B", "Assisting or Promoting Prostitution", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("40C", "Purchasing Prostitution", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("49A", "Harboring Escapee/Concealing from Arrest", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("49B", "Flight to Avoid Prosecution", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("49C", "Flight to Avoid Deportation", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("510", "Bribery", "Property", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("520", "Weapon Law Violations", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("521", "Violation of National Firearm Act of 1934", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("522", "Weapons of Mass Destruction", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("526", "Explosives", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("58A", "Import Violations", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("58B", "Export Violations", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("61A", "Federal Liquor Offenses", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("61B", "Federal Tobacco Offenses", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("620", "Wildlife Trafficking", "Society", NibrsOffenseGroup.GroupA, FederalOnly: true),
        new("64A", "Human Trafficking, Commercial Sex Acts", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("64B", "Human Trafficking, Involuntary Servitude", "Person", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("720", "Animal Cruelty", "Society", NibrsOffenseGroup.GroupA, FederalOnly: false),
        new("90B", "Curfew/Loitering/Vagrancy Violations", "Society", NibrsOffenseGroup.GroupB, FederalOnly: false),
        new("90C", "Disorderly Conduct", "Society", NibrsOffenseGroup.GroupB, FederalOnly: false),
        new("90D", "Driving Under the Influence", "Society", NibrsOffenseGroup.GroupB, FederalOnly: false),
        new("90F", "Family Offenses, Nonviolent", "Society", NibrsOffenseGroup.GroupB, FederalOnly: false),
        new("90G", "Liquor Law Violations", "Society", NibrsOffenseGroup.GroupB, FederalOnly: false),
        new("90J", "Trespass of Real Property", "Society", NibrsOffenseGroup.GroupB, FederalOnly: false),
        new("90K", "Failure to Appear", "Society", NibrsOffenseGroup.GroupB, FederalOnly: true),
        new("90L", "Federal Resource Violations", "Society", NibrsOffenseGroup.GroupB, FederalOnly: true),
        new("90M", "Perjury", "Society", NibrsOffenseGroup.GroupB, FederalOnly: true),
        new("90Z", "All Other Offenses", "Person, Property, Society", NibrsOffenseGroup.GroupB, FederalOnly: false),
    ];

    private static readonly Dictionary<string, NibrsOffense> ByCode =
        All.ToDictionary(o => o.Code, StringComparer.OrdinalIgnoreCase);

    public static NibrsOffense? Find(string? code) =>
        code is not null && ByCode.TryGetValue(code.Trim(), out var offense) ? offense : null;

    public static bool IsKnown(string? code) => Find(code) is not null;
}
