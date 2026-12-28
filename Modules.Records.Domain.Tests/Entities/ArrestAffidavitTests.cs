using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>The probable cause affidavit's own rules (post-MVP item 12, PR 2): its choices, the marking as sworn and its correction.</summary>
public class ArrestAffidavitTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Arrest = Guid.NewGuid();
    private static readonly Guid Affiant = Guid.NewGuid();
    private static readonly Guid Marker = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Sworn = new(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc);

    /// <summary>When every print here was made: half an hour before it was sworn to.</summary>
    private static readonly DateTime Printed = Sworn.AddMinutes(-30);

    private static ArrestAffidavit New(int number = 1, ArrestAffidavit? replaces = null) =>
        new(Jurisdiction, Agency, Arrest, Guid.NewGuid(), number, replaces);

    private static ArrestAffidavitFile Print(ArrestAffidavit affidavit, string form = AffidavitForms.Oath, Guid? affiantUserId = null) =>
        ArrestAffidavitFile.For(affidavit, Guid.NewGuid(), "2026-000123", [1, 2, 3], new AffidavitFingerprints(ArrestAffidavitFile.FingerprintOf(form, ["statement"]), "S", "P"), form, null,
            affiantUserId ?? Affiant, "Rosa Morales", "4127", Marker, Printed);

    private static AffidavitMarking Oath(string name = "Dana Whitfield", string? title = "Magistrate", Guid? userId = null, DateTime? at = null) =>
        new(at ?? Sworn, userId, name, title, null);

    private static ArrestAffidavit SwornOne()
    {
        var affidavit = New();
        affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(), Marker, Now);
        return affidavit;
    }

    private static string CodeOf(Action act) => Assert.Throws<DomainException>(act).Code;

    [Fact]
    public void Choices_AreKept_AndASaveOfTheSameChangesNothing()
    {
        var affidavit = New();
        var lines = new[] { Guid.NewGuid(), Guid.NewGuid() };

        Assert.True(affidavit.SetChoices(lines, Affiant, null));
        Assert.Equal(lines, affidavit.ChargeLines);
        Assert.Equal(Affiant, affidavit.AffiantUserId);
        Assert.False(affidavit.SetChoices(lines, Affiant, null));
        Assert.True(affidavit.SetChoices([], null, AffidavitForms.Declaration));
        Assert.Empty(affidavit.ChargeLines);
    }

    [Fact]
    public void Choices_RefuseAFormThatIsNotOne()
    {
        Assert.Equal("arrest.affidavit.form", CodeOf(() => New().SetChoices([], null, "Verbal")));
    }

    [Fact]
    public void MarkSworn_KeepsWhatThePaperSays_AndNamesThePrint()
    {
        var affidavit = New();
        var print = Print(affidavit);

        affidavit.MarkSworn(print, AffidavitSignings.Paper, Oath(name: "  Dana Whitfield ", title: " Magistrate "), Marker, Now);

        Assert.True(affidavit.IsSworn);
        Assert.Equal(AffidavitSignings.Paper, affidavit.SignedHow);
        Assert.Equal(Sworn, affidavit.SwornAtUtc);
        Assert.Equal("Dana Whitfield", affidavit.OathGiverName);
        Assert.Equal("Magistrate", affidavit.OathGiverTitle);
        Assert.Equal(print.Id, affidavit.SignedFileId);
        Assert.Equal(AffidavitForms.Oath, affidavit.SwornForm);
        Assert.Equal("Rosa Morales", affidavit.AffiantName);
        Assert.Equal("4127", affidavit.AffiantBadge);
        Assert.Equal(Marker, affidavit.MarkedSwornByUserId);
    }

    [Fact]
    public void MarkSworn_RefusesAPrintOfAnotherAffidavit()
    {
        var other = Print(New(2));
        Assert.Equal("arrest.affidavit.print.other", CodeOf(() => New().MarkSworn(other, AffidavitSignings.Paper, Oath(), Marker, Now)));
    }

    [Fact]
    public void MarkSworn_RefusesATimeInTheFuture_ButAllowsAClockALittleAhead()
    {
        var affidavit = New();
        Assert.Equal("arrest.affidavit.sworn-at.future",
            CodeOf(() => affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(at: Now.AddMinutes(6)), Marker, Now)));

        affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(at: Now.AddMinutes(4)), Marker, Now);
        Assert.True(affidavit.IsSworn);
    }

    [Fact]
    public void AnOath_NeedsTheNameOfWhoGaveIt()
    {
        var affidavit = New();
        Assert.Equal("arrest.affidavit.oath-giver",
            CodeOf(() => affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(name: "  "), Marker, Now)));
    }

    [Theory]
    [InlineData("Rosa Morales")]
    [InlineData("rosa  morales")]
    [InlineData("ROSA MORALES.")]
    public void TheAffiant_DoesNotGiveTheirOwnOath_ByName(string typed)
    {
        var affidavit = New();
        Assert.Equal("arrest.affidavit.oath-giver.affiant",
            CodeOf(() => affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(name: typed), Marker, Now)));
    }

    [Fact]
    public void TheAffiant_DoesNotGiveTheirOwnOath_ByPerson()
    {
        var affidavit = New();
        // Chosen from the agency's people under another spelling of the name: the person decides.
        Assert.Equal("arrest.affidavit.oath-giver.affiant",
            CodeOf(() => affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(name: "R. Morales", userId: Affiant), Marker, Now)));
    }

    /// <summary>Two officers of one agency can have one name; a name typed by hand cannot say which of them it is.</summary>
    [Fact]
    public void AnotherOfficerOfTheSameName_GivesTheOath_WhereBothAreKnown()
    {
        var affidavit = New();
        Assert.Equal("arrest.affidavit.oath-giver.affiant",
            CodeOf(() => affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(name: "Rosa Morales"), Marker, Now)));

        affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(name: "Rosa Morales", userId: Guid.NewGuid()), Marker, Now);

        Assert.True(affidavit.IsSworn);
    }

    [Fact]
    public void ADeclaration_AsksForTheCounty_AndNobodyElse()
    {
        var affidavit = New();
        var print = Print(affidavit, AffidavitForms.Declaration);

        Assert.Equal("arrest.affidavit.county",
            CodeOf(() => affidavit.MarkSworn(print, AffidavitSignings.Paper, new AffidavitMarking(Sworn, null, null, null, " "), Marker, Now)));
        Assert.Equal("arrest.affidavit.declaration.oath",
            CodeOf(() => affidavit.MarkSworn(print, AffidavitSignings.Paper, new AffidavitMarking(Sworn, null, "Dana Whitfield", null, "Collin"), Marker, Now)));

        affidavit.MarkSworn(print, AffidavitSignings.Paper, new AffidavitMarking(Sworn, null, null, null, " Collin "), Marker, Now);
        Assert.Equal("Collin", affidavit.DeclarationCounty);
        Assert.Null(affidavit.OathGiverName);
        Assert.Equal(AffidavitForms.Declaration, affidavit.SwornForm);
    }

    [Fact]
    public void AnOath_TakesNoCounty()
    {
        var affidavit = New();
        Assert.Equal("arrest.affidavit.oath.county",
            CodeOf(() => affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath() with { DeclarationCounty = "Collin" }, Marker, Now)));
    }

    [Fact]
    public void OnceSworn_NothingChanges_AndItIsNotSwornTwice()
    {
        var affidavit = SwornOne();

        Assert.Equal("arrest.affidavit.sworn", CodeOf(() => affidavit.SetChoices([], null, null)));
        Assert.Equal("arrest.affidavit.sworn", CodeOf(() => affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(), Marker, Now)));
        Assert.Equal("arrest.affidavit.sworn", CodeOf(affidavit.EnsureNotSworn));
    }

    [Fact]
    public void AMistakeInTheMarking_IsCorrectedWithAReason_AndThePrintStays()
    {
        var affidavit = SwornOne();
        var print = affidavit.SignedFileId;
        var later = Now.AddHours(2);

        affidavit.CorrectMarking(Oath(at: Sworn.AddHours(1)), " Wrong hour typed ", Printed, Marker, later);

        Assert.Equal(Sworn.AddHours(1), affidavit.SwornAtUtc);
        Assert.Equal("Wrong hour typed", affidavit.CorrectionReason);
        Assert.Equal(later, affidavit.CorrectedAtUtc);
        Assert.Equal(print, affidavit.SignedFileId);
        Assert.True(affidavit.IsSworn);
    }

    [Fact]
    public void WhatTheMarkingFirstSaid_IsKept_HoweverOftenItIsCorrected()
    {
        var affidavit = SwornOne();
        Assert.Null(affidavit.FirstSwornAtUtc);

        affidavit.CorrectMarking(Oath(name: "Dana Whitman", at: Sworn.AddHours(1)), "Wrong name", Printed, Marker, Now);
        affidavit.CorrectMarking(Oath(name: "Dana Whitmore", title: "Judge", at: Sworn.AddHours(2)), "Wrong again", Printed, Marker, Now);

        Assert.Equal((Sworn, "Dana Whitfield", "Magistrate"), (affidavit.FirstSwornAtUtc!.Value, affidavit.FirstOathGiverName, affidavit.FirstOathGiverTitle));
        Assert.Equal("Dana Whitmore", affidavit.OathGiverName);
    }

    [Fact]
    public void ATimeBeforeThePrintWasMade_IsRefused_BeyondWhatClocksDiffer()
    {
        var affidavit = New();

        Assert.Equal("arrest.affidavit.sworn-at.before-print",
            CodeOf(() => affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(at: Printed.AddMinutes(-6)), Marker, Now)));
        affidavit.MarkSworn(Print(affidavit), AffidavitSignings.Paper, Oath(at: Printed.AddMinutes(-4)), Marker, Now);

        Assert.Equal("arrest.affidavit.sworn-at.before-print",
            CodeOf(() => affidavit.CorrectMarking(Oath(at: Printed.AddDays(-1)), "Wrong day", Printed, Marker, Now)));
        // Its file is gone (a court order took it): nothing is left to compare with.
        affidavit.CorrectMarking(Oath(at: Printed.AddDays(-1)), "Wrong day", null, Marker, Now);
    }

    [Fact]
    public void ACorrection_NeedsAReason_AChange_AndASwornAffidavit()
    {
        var affidavit = SwornOne();

        Assert.Equal("arrest.affidavit.correction.reason", CodeOf(() => affidavit.CorrectMarking(Oath(at: Sworn.AddHours(1)), " ", Printed, Marker, Now)));
        Assert.Equal("arrest.affidavit.correction.nothing", CodeOf(() => affidavit.CorrectMarking(Oath(), "Checked again", Printed, Marker, Now)));
        Assert.Equal("arrest.affidavit.oath-giver.affiant", CodeOf(() => affidavit.CorrectMarking(Oath(name: "Rosa Morales"), "Wrong name", Printed, Marker, Now)));
        Assert.Equal("arrest.affidavit.not-sworn", CodeOf(() => New().CorrectMarking(Oath(), "Wrong date", Printed, Marker, Now)));
    }

    [Fact]
    public void OnlyASwornAffidavitOfTheSameArrest_IsReplaced()
    {
        var sworn = SwornOne();
        var replacement = New(2, sworn);
        Assert.Equal(sworn.Id, replacement.ReplacesAffidavitId);
        Assert.False(replacement.IsSworn);

        Assert.Equal("arrest.affidavit.replaces.not-sworn", CodeOf(() => New(2, New())));
        Assert.Equal("arrest.affidavit.replaces.other-arrest",
            CodeOf(() => new ArrestAffidavit(Jurisdiction, Agency, Guid.NewGuid(), Guid.NewGuid(), 1, sworn)));
    }

    [Fact]
    public void AFingerprint_TellsPartsApart_WhateverTheyHold()
    {
        var one = ArrestAffidavitFile.FingerprintOf(AffidavitForms.Oath, ["ab", "c"]);

        Assert.Equal(one, ArrestAffidavitFile.FingerprintOf(AffidavitForms.Oath, ["ab", "c"]));
        Assert.NotEqual(one, ArrestAffidavitFile.FingerprintOf(AffidavitForms.Oath, ["a", "bc"]));
        Assert.NotEqual(one, ArrestAffidavitFile.FingerprintOf(AffidavitForms.Declaration, ["ab", "c"]));
        Assert.NotEqual(ArrestAffidavitFile.FingerprintOf(AffidavitForms.Oath, [null]), ArrestAffidavitFile.FingerprintOf(AffidavitForms.Oath, [""]));
    }

    [Fact]
    public void AKeptFile_HoldsItsBytesAndTheirHash()
    {
        var file = Print(New());

        Assert.Equal([1, 2, 3], file.Content);
        Assert.Equal(ArrestAffidavitFile.HashOf([1, 2, 3]), file.Sha256);
        Assert.Equal(3, file.Length);
    }

    [Fact]
    public void Texas_HasItsTitleItsTitlesAndTheDeclaration_AndNoOtherStateHasAnyOfThem()
    {
        var texas = StateProfile.Texas.Affidavit;
        Assert.Equal("Probable cause affidavit", texas.Title);
        Assert.True(texas.HasDeclarationForm);
        Assert.Contains("Magistrate", texas.OathGiverTitles);
        Assert.NotNull(texas.ProtectiveOrderReminder);

        foreach (var state in new[] { new StateProfile("OK"), StateProfile.Unknown })
        {
            var rules = state.Affidavit;
            Assert.Equal("Affidavit in support of arrest", rules.Title);
            Assert.False(rules.HasDeclarationForm);
            Assert.Empty(rules.OathGiverTitles);
            Assert.Empty(rules.ProtectiveOrderSections);
            Assert.Null(rules.ProtectiveOrderReminder);
            Assert.Null(rules.OathLaw);
            // Nor in the wording an agency's attorney reads on the settings page, which names no law where none is on file.
            Assert.Equal(["Title", "Above the statement", "Below an affidavit that is sworn"], rules.Wording.Select(w => w.Where));
            Assert.All(rules.Wording, w => Assert.Null(w.Law));
            foreach (var text in rules.Wording.Select(w => w.Text).Append(rules.OathLine).Append(rules.JuvenileNote))
            {
                Assert.DoesNotContain("Texas", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Code of Criminal Procedure", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("peace officer", text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void TexasWording_HoldsEveryFixedPartWithItsLaw()
    {
        var texas = StateProfile.Texas.Affidavit;
        Assert.Equal(
            [("Title", null), ("Above the statement", null), ("Below an affidavit that is sworn", texas.OathLaw), ("Below a declaration under penalty of perjury", texas.DeclarationLaw)],
            texas.Wording.Select(w => (w.Where, w.Law)));
        Assert.Equal(texas.StatementHeading, texas.Wording[1].Text);
        Assert.Contains(texas.OathLine, texas.Wording[2].Text);
        // The affiant swears to no more than every affiant can: a clerk who may edit arrests is not a peace officer.
        Assert.DoesNotContain("peace officer", texas.StatementHeading);
        Assert.Contains("art. 15.052", texas.ProtectiveOrderReminder);
        Assert.Contains("art. 14.06(a-1)", texas.ProtectiveOrderReminder);
        Assert.Contains("602.002(18)", texas.OathNote);
        Assert.Contains("I declare under penalty of perjury that the foregoing is true and correct. Executed in", texas.Wording[3].Text);
    }

    [Theory]
    [InlineData("22.011", true)]
    [InlineData("22.011(a)(1)", true)]
    [InlineData("42.072", true)]
    [InlineData("20A.02", true)]
    [InlineData("22.01", false)]
    [InlineData("22.0111", false)]
    [InlineData("49.04", false)]
    [InlineData(null, false)]
    public void TheProtectiveOrderSections_AreMatchedWhole(string? section, bool expected)
    {
        Assert.Equal(expected, AffidavitRules.Texas.IsProtectiveOrderSection(section));
        Assert.False(AffidavitRules.Neutral.IsProtectiveOrderSection(section));
    }
}
