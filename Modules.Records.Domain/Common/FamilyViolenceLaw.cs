namespace Modules.Records.Domain.Common;

/// <summary>
/// What a state's law has an officer do on a family violence call, as cited beside each question (post-MVP item 7, D2). Null on a state's
/// profile where no such law is on file (<see cref="StateProfile.FamilyViolenceLawOn"/>): an agency there answers the section without a
/// citation, and is not asked what only this law asks (the foster home and the military).
/// </summary>
/// <param name="Notice">The written notice to an adult victim.</param>
/// <param name="Report">The written report and what it holds.</param>
/// <param name="FosterHome">The report to the Department of Family and Protective Services where the address, or that of somebody involved, is a foster home.</param>
/// <param name="FosterHomeHours">Within how many hours of the start of the investigation or the call.</param>
/// <param name="Military">The notice to the suspect's military legal office or provost marshal.</param>
/// <param name="EmergencyOrder">When a magistrate must issue an order for emergency protection.</param>
/// <param name="Breathing">Impeding breath or circulation, and the offense level it makes an assault.</param>
/// <param name="BreathingLevel">That level, as text ("a third degree felony").</param>
public sealed record FamilyViolenceLaw(
    string Notice,
    string Report,
    string FosterHome,
    int FosterHomeHours,
    string Military,
    string EmergencyOrder,
    string Breathing,
    string BreathingLevel)
{
    /// <summary>
    /// The day the Texas chapter moves: chapter 5 of the Code of Criminal Procedure is repealed and chapter 5A takes its place, with no
    /// change of substance (Acts 2025, 89th Leg., ch. 202, H.B. 1610).
    /// </summary>
    public static readonly DateOnly TexasRenumberedOn = new(2027, 4, 1);

    private static readonly FamilyViolenceLaw TexasChapter5 = Texas(
        "art. 5.04(b)", "art. 5.05(a)", "art. 5.05(a-1)", "art. 5.05(a-2)");

    private static readonly FamilyViolenceLaw TexasChapter5A = Texas(
        "art. 5A.006", "art. 5A.009(a)", "art. 5A.009(c)", "art. 5A.009(b)");

    /// <summary>
    /// Texas, by the number the law has on <paramref name="day"/>, the day of the report, so an old report cites what it was written under.
    /// Read on the statute text on 2026-12-23 (<c>Documents/specs/family-violence.md</c>, "The law").
    /// </summary>
    public static FamilyViolenceLaw TexasOn(DateOnly day) => day < TexasRenumberedOn ? TexasChapter5 : TexasChapter5A;

    private static FamilyViolenceLaw Texas(string notice, string report, string fosterHome, string military) => new(
        $"Code of Criminal Procedure {notice}",
        $"Code of Criminal Procedure {report}",
        $"Code of Criminal Procedure {fosterHome}",
        24,
        $"Code of Criminal Procedure {military}",
        "Code of Criminal Procedure art. 17.292(b)",
        "Penal Code 22.01(b)(2)(B)",
        "a third degree felony");
}
