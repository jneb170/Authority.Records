using Modules.Records.Domain.Common;
using static Modules.Records.Domain.Entities.Interfaces.InterfaceDestinationKind;
using static Modules.Records.Domain.Entities.Interfaces.InterfaceReleaseAnswer;
using static Modules.Records.Domain.Entities.Interfaces.InterfaceReleaseBasis;
using static Modules.Records.Domain.Entities.Interfaces.InterfaceReleaseCondition;
using static Modules.Records.Domain.Entities.Interfaces.InterfaceReleaseSubject;

namespace Modules.Records.Domain.Entities.Interfaces;

public sealed partial class InterfaceReleaseTable
{
    private const string ReportedByItsOwnRules =
        "Roadmap 1.15 and 3.3, D24: the monthly crime report carries no names and follows its own rules, not this engine's.";

    /// <summary>
    /// 58.008 speaks of records "concerning a child"; without the child's part the message is not one. 58.001(d) does the same to a
    /// document that names both: the child's part is destroyed and the adult's kept.
    /// </summary>
    private const string WithoutTheChildsPart = "Family Code 58.008(a), (b), 58.001(d), read 2026-12-23.";

    /// <summary>
    /// Only the custodian may open a sealed record (58.259(b)), and whoever asks is told that none exists (58.259(c)); others inspect
    /// one by the juvenile court's order (58.260(a)), which no rule can hold.
    /// </summary>
    private const string OnlyTheCustodian = "Family Code 58.259(a)(3), (b), (c), 58.260(a), read 2026-12-23.";

    /// <summary>
    /// "To other criminal justice agencies" and "for criminal justice purposes" (411.0765(a)(1), (2)). The second carries a county's jail
    /// and prosecutor, since 411.082(3) names federal and state agencies only: detention and prosecution are the administration of
    /// criminal justice (Code of Criminal Procedure art. 66.001(1)), as is keeping criminal history. The statute asks for no mark: we do.
    /// </summary>
    private const string ForCriminalJustice =
        "Government Code 411.0765(a)(1), (2), 411.082(3), (4), Code of Criminal Procedure art. 66.001(1), read 2026-12-23.";

    /// <summary>
    /// Disclosing the name, address or telephone number of a victim with a pseudonym, to someone who is not assisting in the
    /// investigation or the prosecution, is an offense.
    /// </summary>
    private const string NotAssisting = "Code of Criminal Procedure arts. 58.107(a), 58.156(a), 58.206(a), 58.256(a), read 2026-12-23.";

    /// <summary>
    /// A child victim's identity goes to nobody who is not assisting in the investigation, prosecution or defense: under 17, or under 18
    /// for trafficking (58.255). Disclosing the name, address or telephone number is an offense.
    /// </summary>
    private const string ChildVictimToThoseAssisting =
        "Code of Criminal Procedure arts. 58.105, 58.107(b), 58.155, 58.156(b), 58.205, 58.206(b), 58.255, 58.256(b), read 2026-12-23.";

    /// <summary>
    /// Texas, version 1. The specification's "The release table" is the same table in words, with what each cell was read from; the two
    /// change together.
    /// </summary>
    /// <remarks>
    /// Every cell that rests on a statute was read against its text as the Legislature publishes it
    /// (<c>https://tcss.legis.texas.gov/resources/</c>, which <c>statutes.capitol.texas.gov</c> shows). Two cells the text does not
    /// settle stay <see cref="Proposed"/> and withhold: a child's record to a prosecutor, and a child victim's identity to another
    /// system of the agency's own.
    /// </remarks>
    public static InterfaceReleaseTable Texas { get; } = new(UsStates.Texas, 1, new Dictionary<(InterfaceReleaseSubject, InterfaceDestinationKind), InterfaceReleaseCell>
    {
        [(Child, OwnSystem)] = new(Send, Checked, "Family Code 58.008(b)(2), read 2026-12-23.", KeepsChildrensRecordsApart),
        [(Child, Jail)] = new(Withhold, Checked, "Family Code 51.12(a), 58.008(b)(2), read 2026-12-23."),
        [(Child, Prosecutor)] = new(Send, Proposed,
            "Not settled by the text. Family Code 58.008(d)(2) lets a criminal justice agency inspect or copy a child's record, and Government Code "
            + "411.082(3) names federal and state agencies only; Family Code 52.04(c) sends a referral through juvenile probation first.",
            TakesJuvenileReferrals),
        [(Child, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(Child, StateRepository)] = new(Send, Checked,
            "Family Code 58.001(c), 58.008(b)(3), 58.104(a), read 2026-12-23.", JuvenileReferralRecorded),

        [(AdultBesideAChild, OwnSystem)] = new(SendChanged, Checked, WithoutTheChildsPart),
        [(AdultBesideAChild, Jail)] = new(SendChanged, Checked, WithoutTheChildsPart),
        [(AdultBesideAChild, Prosecutor)] = new(SendChanged, Checked, WithoutTheChildsPart),
        [(AdultBesideAChild, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(AdultBesideAChild, StateRepository)] = new(SendChanged, Checked, WithoutTheChildsPart),

        [(Sealed, OwnSystem)] = new(Withhold, Checked, OnlyTheCustodian),
        [(Sealed, Jail)] = new(Withhold, Checked, OnlyTheCustodian),
        [(Sealed, Prosecutor)] = new(Withhold, Checked, OnlyTheCustodian),
        [(Sealed, StateCrimeReporting)] = new(Withhold, Product, ReportedByItsOwnRules),
        [(Sealed, StateRepository)] = new(Withhold, Checked, OnlyTheCustodian),

        [(Nondisclosure, OwnSystem)] = new(Send, Checked, ForCriminalJustice),
        [(Nondisclosure, Jail)] = new(Send, Checked, ForCriminalJustice, CarriesOrderMark),
        [(Nondisclosure, Prosecutor)] = new(Send, Checked, ForCriminalJustice, CarriesOrderMark),
        [(Nondisclosure, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(Nondisclosure, StateRepository)] = new(Send, Checked, ForCriminalJustice, CarriesOrderMark),

        [(ProtectedVictim, OwnSystem)] = new(SendChanged, Checked,
            "Code of Criminal Procedure arts. 58.103(d)(1), 58.107(a), 58.153(c)(1), 58.203(c)(1), 58.253(c)(1), read 2026-12-23."),
        [(ProtectedVictim, Jail)] = new(Withhold, Checked, NotAssisting),
        [(ProtectedVictim, Prosecutor)] = new(Send, Owner, "The prosecutor's packet keeps the true name (the owner on 1.27: Documents/core-wrapup-2026-12.md)."),
        [(ProtectedVictim, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(ProtectedVictim, StateRepository)] = new(Withhold, Checked, NotAssisting),

        [(ChildVictim, OwnSystem)] = new(Send, Proposed,
            "Not settled by the text. Code of Criminal Procedure arts. 58.105, 58.155, 58.205 and 58.255 let a child victim's identity go only to a "
            + "person assisting in the investigation, prosecution or defense, and nothing says who uses another system of the agency's."),
        [(ChildVictim, Jail)] = new(Withhold, Checked, ChildVictimToThoseAssisting),
        [(ChildVictim, Prosecutor)] = new(Send, Checked,
            "Code of Criminal Procedure arts. 2A.209(b), (c), 58.105, 58.155, 58.205, 58.255, read 2026-12-23."),
        [(ChildVictim, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(ChildVictim, StateRepository)] = new(Withhold, Checked, ChildVictimToThoseAssisting),

        [(NotApproved, OwnSystem)] = new(Send, Product, "D26: by the message type's trigger.", MessageTypeGoesBeforeApproval),
        [(NotApproved, Jail)] = new(Send, Product, "D26: an arrest goes when the person does, hours before its report is approved.", MessageTypeGoesBeforeApproval),
        [(NotApproved, Prosecutor)] = new(Withhold, Product, "D26: on approval."),
        [(NotApproved, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(NotApproved, StateRepository)] = new(Withhold, Product, "D26: on approval."),
    });
}
