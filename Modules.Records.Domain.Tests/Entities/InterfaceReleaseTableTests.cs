using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using static Modules.Records.Domain.Entities.Interfaces.InterfaceDestinationKind;
using static Modules.Records.Domain.Entities.Interfaces.InterfaceReleaseAnswer;
using static Modules.Records.Domain.Entities.Interfaces.InterfaceReleaseBasis;
using static Modules.Records.Domain.Entities.Interfaces.InterfaceReleaseCondition;
using static Modules.Records.Domain.Entities.Interfaces.InterfaceReleaseSubject;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Roadmap 1G.0 PR 12a, D19 and D20: the Texas release table, cell by cell, as the specification has it, and what a cell nobody has
/// checked decides. A change to a cell changes this list and the specification's table with it, and raises the version.
/// </summary>
public sealed class InterfaceReleaseTableTests
{
    private static readonly InterfaceReleaseTable Texas = StateProfile.FromConfigValue(UsStates.Texas).InterfaceReleaseTable!;

    /// <summary>Every cell: what it says, on what basis, and what must be true for it to say more than withhold.</summary>
    public static TheoryData<InterfaceReleaseSubject, InterfaceDestinationKind, InterfaceReleaseAnswer, InterfaceReleaseBasis, InterfaceReleaseCondition> Cells => new()
    {
        { Child, OwnSystem, Send, Checked, KeepsChildrensRecordsApart },
        { Child, Jail, Withhold, Checked, None },
        { Child, Prosecutor, Send, Proposed, TakesJuvenileReferrals },
        { Child, StateCrimeReporting, Send, Product, None },
        { Child, StateRepository, Send, Checked, JuvenileReferralRecorded },
        { AdultBesideAChild, OwnSystem, SendChanged, Checked, None },
        { AdultBesideAChild, Jail, SendChanged, Checked, None },
        { AdultBesideAChild, Prosecutor, SendChanged, Checked, None },
        { AdultBesideAChild, StateCrimeReporting, Send, Product, None },
        { AdultBesideAChild, StateRepository, SendChanged, Checked, None },
        { Sealed, OwnSystem, Withhold, Checked, None },
        { Sealed, Jail, Withhold, Checked, None },
        { Sealed, Prosecutor, Withhold, Checked, None },
        { Sealed, StateCrimeReporting, Withhold, Product, None },
        { Sealed, StateRepository, Withhold, Checked, None },
        { Nondisclosure, OwnSystem, Send, Checked, None },
        { Nondisclosure, Jail, Send, Checked, CarriesOrderMark },
        { Nondisclosure, Prosecutor, Send, Checked, CarriesOrderMark },
        { Nondisclosure, StateCrimeReporting, Send, Product, None },
        { Nondisclosure, StateRepository, Send, Checked, CarriesOrderMark },
        { ProtectedVictim, OwnSystem, SendChanged, Checked, None },
        { ProtectedVictim, Jail, Withhold, Checked, None },
        { ProtectedVictim, Prosecutor, Send, Owner, None },
        { ProtectedVictim, StateCrimeReporting, Send, Product, None },
        { ProtectedVictim, StateRepository, Withhold, Checked, None },
        { ChildVictim, OwnSystem, Send, Proposed, None },
        { ChildVictim, Jail, Withhold, Checked, None },
        { ChildVictim, Prosecutor, Send, Checked, None },
        { ChildVictim, StateCrimeReporting, Send, Product, None },
        { ChildVictim, StateRepository, Withhold, Checked, None },
        { NotApproved, OwnSystem, Send, Product, MessageTypeGoesBeforeApproval },
        { NotApproved, Jail, Send, Product, MessageTypeGoesBeforeApproval },
        { NotApproved, Prosecutor, Withhold, Product, None },
        { NotApproved, StateCrimeReporting, Send, Product, None },
        { NotApproved, StateRepository, Withhold, Product, None },
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void Each_cell_says_what_the_specification_says(
        InterfaceReleaseSubject subject, InterfaceDestinationKind destination, InterfaceReleaseAnswer answer, InterfaceReleaseBasis basis,
        InterfaceReleaseCondition condition)
    {
        var cell = Texas.Cell(subject, destination)!;

        Assert.Equal((answer, basis, condition), (cell.Answer, cell.Basis, cell.Condition));
        Assert.False(string.IsNullOrWhiteSpace(cell.Reading));
        // A reading nobody has checked against the statute withholds, whatever it says.
        Assert.Equal(basis == Proposed ? Withhold : answer, cell.Decides);
    }

    [Fact]
    public void The_table_has_a_cell_for_every_row_and_column_and_none_for_another_kind_of_destination()
    {
        var subjects = Enum.GetValues<InterfaceReleaseSubject>();
        Assert.Equal(subjects.Length * InterfaceReleaseTable.Columns.Count, Cells.Count());
        foreach (var subject in subjects)
            foreach (var kind in Enum.GetValues<InterfaceDestinationKind>())
                Assert.Equal(InterfaceReleaseTable.Columns.Contains(kind), Texas.Cell(subject, kind) is not null);
    }

    [Fact]
    public void A_cell_read_against_the_statute_says_which_and_on_what_day()
    {
        var cells = Enum.GetValues<InterfaceReleaseSubject>()
            .SelectMany(subject => InterfaceReleaseTable.Columns.Select(kind => Texas.Cell(subject, kind)!)).ToList();

        var read = cells.Where(c => c.Basis == Checked).ToList();
        Assert.Equal(21, read.Count);
        Assert.All(read, c => Assert.Matches(@"^(Family Code|Government Code|Code of Criminal Procedure) .*\d.*, read \d{4}-\d{2}-\d{2}\.$", c.Reading));
        // Read too, but the text does not settle them: they say what is open, claim no reading, and withhold.
        var open = cells.Where(c => c.Basis == Proposed).ToList();
        Assert.Equal(2, open.Count);
        Assert.All(open, c =>
        {
            Assert.StartsWith("Not settled by the text. ", c.Reading, StringComparison.Ordinal);
            Assert.Equal(Withhold, c.Decides);
        });
    }

    [Fact]
    public void Only_Texas_has_a_table_and_a_stored_decision_names_it_by_state_and_version()
    {
        Assert.Equal((UsStates.Texas, "TX-1"), (Texas.State, Texas.Name));
        Assert.True(Texas.Name.Length <= InterfaceReleaseTable.NameMaxLength);
        Assert.All(UsStates.All.Where(s => s.Code != UsStates.Texas), s => Assert.Null(StateProfile.FromConfigValue(s.Code).InterfaceReleaseTable));
    }

    [Fact]
    public void An_answer_and_a_basis_nobody_set_withhold()
    {
        Assert.Equal(Withhold, default(InterfaceReleaseAnswer));
        Assert.Equal(Proposed, default(InterfaceReleaseBasis));
        Assert.Equal(Withhold, new InterfaceReleaseCell(Send, default, "unread").Decides);
    }
}
