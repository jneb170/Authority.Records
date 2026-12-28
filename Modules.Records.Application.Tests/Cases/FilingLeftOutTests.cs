using Modules.Records.Application.Cases.Filing;

namespace Modules.Records.Application.Tests.Cases;

/// <summary>
/// What a filing's cover and the officer's statement say is not in the packet (roadmap 1.8; the owner's rulings of 26 December 2026). The two are built of
/// the same facts, so nobody certifies what the cover denies.
/// </summary>
public sealed class FilingLeftOutTests
{
    private const string Never =
        "other details of the report, the case, the arrests, the citations and the property, such as booking, family violence and offense coding; "
        + "what is recorded only on the warrants, protection orders, dispatch calls, field contacts, vehicles, people and places of the report, "
        + "its arrests, its citations and its property, their files and photos included; arrests, citations and property that are not on the report, and arrests and citations "
        + "of a juvenile other than the defendant, their narratives, files and photos included; anything that a court order closed; physical evidence; digital evidence kept in another system; "
        + "what was deleted, or removed from a record, and is still held";

    private static FilingPacketRecordLeftOut Of(string number, int files, int narratives = 0, int photos = 0, string kind = FilingRecordKinds.Arrest, string? reason = null) =>
        new(Guid.NewGuid(), kind, number, files, narratives, photos, reason);

    private static DisclosableRecord On(string number, string kind = FilingRecordKinds.Arrest) => new(Guid.NewGuid(), kind, number, 1, null);

    [Fact]
    public void EveryPacket_SaysWhatNoneHolds()
    {
        Assert.Empty(FilingLeftOut.Nothing.Phrases([], []));
        Assert.Equal([$"Not in this packet: {Never}. Ask the agency for it."], FilingLeftOut.Nothing.Notices([]));
        Assert.Equal($", except the following, which is not in this packet: {Never}", FilingLeftOut.Nothing.Except([], []));
    }

    [Fact]
    public void WhatOneFilingLeavesOut_IsCountedByRecord_OnTheCoverAndInTheStatement()
    {
        var leftOut = new FilingLeftOut(
            [
                Of("26-1", 1), Of("26-2", 2, 1, 3), Of("26-3", 0, 2, reason: FilingPacketRecordLeftOut.AgeUnknown), Of("26-1", 0, photos: 1, reason: FilingPacketRecordLeftOut.NoImage),
                Of("55", 1, kind: FilingRecordKinds.Citation), Of("3", 2, kind: FilingRecordKinds.Property),
            ], HasUnread: true);

        Assert.Equal(
            [
                $"Not in this packet: {Never}. Ask the agency for it.",
                "1 file of arrest 26-1 is not in this packet. Ask the records office.",
                "1 narrative, 2 files and 3 booking photos of arrest 26-2 are not in this packet. Ask the records office.",
                "2 narratives of arrest 26-3 are not in this packet, because the person's date of birth is not recorded. Ask the records office.",
                "1 booking photo of arrest 26-1 is not in this packet, because the image is missing. Ask the records office.",
                "1 file of citation 55 is not in this packet. Ask the records office.",
                "2 files of item 3 are not in this packet. Ask the records office.",
                "Some details of arrests 26-1, 26-4 and citation 55 are withheld and marked [Withheld]. Ask the records office.",
                "A record that the officer who made this packet cannot read is not in it, with its narratives and files. Ask the agency for it.",
            ],
            leftOut.Notices([On("26-1"), On("26-4"), On("55", FilingRecordKinds.Citation)]));
        Assert.Equal(
            $", except the following, which is not in this packet: {Never}; what the checklist marks to follow: Lab report, Body-worn video; 1 file of arrest 26-1; "
            + "1 narrative, 2 files and 3 booking photos of arrest 26-2; 2 narratives of arrest 26-3, because the person's date of birth is not recorded; "
            + "1 booking photo of arrest 26-1, because the image is missing; 1 file of citation 55; 2 files of item 3; "
            + "the details of citations 55, 56 marked [Withheld]; a record that I cannot read, with its narratives and files",
            leftOut.Except([On("55", FilingRecordKinds.Citation), On("56", FilingRecordKinds.Citation)], ["Lab report", "Body-worn video"]));
    }

    [Fact]
    public void TheForms_SayTheSameNeverSent()
    {
        var forms = File.ReadAllText(Path.Combine(RepositoryRoot(), "web", "src", "features", "cases", "filingFiles.ts"));
        Assert.Contains($"'{FilingLeftOut.NeverSent}'", forms, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Arrest 26-1 has 2 files of its own.", "Arrest [not shown] has 2 files of its own.")]
    [InlineData("1 file of arrest 26-1; 1 file of arrest 26-10", "1 file of arrest [not shown]; 1 file of arrest 26-10")]
    [InlineData("the narratives of arrests 26\n7, 26-1.", "the narratives of arrests 26\n7, [not shown].")]
    [InlineData("Some details of arrest 26-9 and citations 55, 26-1 are withheld.", "Some details of arrest 26-9 and citations 55, [not shown] are withheld.")]
    [InlineData("2 files of item 26-1; 1 file of citation 26-1", "2 files of item [not shown]; 1 file of citation [not shown]")]
    [InlineData("other details of the report, 26-1 files of arrest 26-2", "other details of the report, 26-1 files of arrest 26-2")]
    [InlineData("filing 26-1 of the case", "filing 26-1 of the case")]
    public void ACopyWithoutARecord_DoesNotSayItsNumber(string sentence, string shown) =>
        Assert.Equal(shown, FilingPacketRecords.WithoutNumbers(sentence, ["26-1"]));

    [Theory]
    [InlineData("Told by [Withheld].", "Told by Vera.", true)]
    [InlineData("[Withheld] and [Withheld] left", "Vera and Una and Ida left", true)]
    [InlineData("Told by [Withheld].", "Told by [Withheld].", true)]
    [InlineData("Told by Vera.", "Told by Vera.", true)]
    [InlineData("Told by Vera.", "Told by [Withheld].", false)]
    [InlineData("Told by [Withheld].", "Told of Vera.", false)]
    [InlineData("Told by [Withheld] twice.", "Told by Vera.", false)]
    [InlineData("ab[Withheld]ba", "aba", false)]
    [InlineData("a[Withheld]b[Withheld]b", "a1b", false)]
    public void ATextWithDetailsReplaced_FitsWhatItWasMadeFrom(string replaced, string text, bool fits) =>
        Assert.Equal(fits, FilingRecords.Fills(replaced, text));

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
