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
    /// Texas, version 1. The specification's "The release table" is the same table in words, with each cell's reading and the day it
    /// was read; the two change together.
    /// </summary>
    public static InterfaceReleaseTable Texas { get; } = new(UsStates.Texas, 1, new Dictionary<(InterfaceReleaseSubject, InterfaceDestinationKind), InterfaceReleaseCell>
    {
        [(Child, OwnSystem)] = new(Send, Proposed, "Family Code 58.008(b), (d).", KeepsChildrensRecordsApart),
        [(Child, Jail)] = new(Withhold, Proposed, "Family Code 58.008(b)."),
        [(Child, Prosecutor)] = new(Send, Proposed, "Family Code 58.008(d).", TakesJuvenileReferrals),
        [(Child, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(Child, StateRepository)] = new(Send, Proposed, "Family Code 58.001(c), 58.104(a).", JuvenileReferralRecorded),

        [(AdultBesideAChild, OwnSystem)] = new(SendChanged, Proposed, "Family Code 58.008(b)."),
        [(AdultBesideAChild, Jail)] = new(SendChanged, Proposed, "Family Code 58.008(b)."),
        [(AdultBesideAChild, Prosecutor)] = new(SendChanged, Proposed, "Family Code 58.008(b)."),
        [(AdultBesideAChild, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(AdultBesideAChild, StateRepository)] = new(SendChanged, Proposed, "Family Code 58.008(b)."),

        [(Sealed, OwnSystem)] = new(Withhold, Proposed, "Family Code 58.259, 58.260."),
        [(Sealed, Jail)] = new(Withhold, Proposed, "Family Code 58.259, 58.260."),
        [(Sealed, Prosecutor)] = new(Withhold, Proposed, "Family Code 58.259, 58.260."),
        [(Sealed, StateCrimeReporting)] = new(Withhold, Product, ReportedByItsOwnRules),
        [(Sealed, StateRepository)] = new(Withhold, Proposed, "Family Code 58.259, 58.260."),

        [(Nondisclosure, OwnSystem)] = new(Send, Proposed, "Government Code 411.0765(a)."),
        [(Nondisclosure, Jail)] = new(Send, Proposed, "Government Code 411.0765(a).", CarriesOrderMark),
        [(Nondisclosure, Prosecutor)] = new(Send, Proposed, "Government Code 411.0765(a).", CarriesOrderMark),
        [(Nondisclosure, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(Nondisclosure, StateRepository)] = new(Send, Proposed, "Government Code 411.0765(a).", CarriesOrderMark),

        [(ProtectedVictim, OwnSystem)] = new(SendChanged, Proposed, "Code of Criminal Procedure ch. 58."),
        [(ProtectedVictim, Jail)] = new(Withhold, Proposed, "Victims are never carried to a jail."),
        [(ProtectedVictim, Prosecutor)] = new(Send, Owner, "The prosecutor's packet keeps the true name (the owner on 1.27: Documents/core-wrapup-2026-12.md)."),
        [(ProtectedVictim, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(ProtectedVictim, StateRepository)] = new(Withhold, Proposed, "Victims are never carried to the repository."),

        [(ChildVictim, OwnSystem)] = new(Send, Proposed, "Code of Criminal Procedure arts. 58.105, 58.107, 58.155, 58.205, 58.255."),
        [(ChildVictim, Jail)] = new(Withhold, Proposed, "Victims are never carried to a jail."),
        [(ChildVictim, Prosecutor)] = new(Send, Proposed, "Code of Criminal Procedure arts. 58.105, 58.107, 58.155, 58.205, 58.255."),
        [(ChildVictim, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(ChildVictim, StateRepository)] = new(Withhold, Proposed, "Victims are never carried to the repository."),

        [(NotApproved, OwnSystem)] = new(Send, Product, "D26: by the message type's trigger.", MessageTypeGoesBeforeApproval),
        [(NotApproved, Jail)] = new(Send, Product, "D26: an arrest goes when the person does, hours before its report is approved.", MessageTypeGoesBeforeApproval),
        [(NotApproved, Prosecutor)] = new(Withhold, Product, "D26: on approval."),
        [(NotApproved, StateCrimeReporting)] = new(Send, Product, ReportedByItsOwnRules),
        [(NotApproved, StateRepository)] = new(Withhold, Product, "D26: on approval."),
    });
}
