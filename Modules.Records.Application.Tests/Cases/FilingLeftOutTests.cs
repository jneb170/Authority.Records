using Modules.Records.Application.Cases.Filing;

namespace Modules.Records.Application.Tests.Cases;

/// <summary>
/// What a filing's cover and the officer's statement say is not in the packet (roadmap 1.8; the owner's ruling of 26 December 2026). The two are built of
/// the same facts, so nobody certifies what the cover denies.
/// </summary>
public sealed class FilingLeftOutTests
{
    private const string Never =
        "other details of the report, the case and the arrests, such as booking, family violence and offense coding; "
        + "what is recorded only on the warrants, protection orders, dispatch calls, citations, field contacts, vehicles, property, people and places of the report "
        + "and its arrests, or on other arrests, their narratives and files included; physical evidence; booking photos; digital evidence kept in another system; "
        + "what was deleted, or removed from a record, and is still held";

    private static FilingPacketArrestFiles Of(string number, int files, int narratives = 0) => new(Guid.NewGuid(), number, files, narratives);

    [Fact]
    public void EveryPacket_SaysWhatNoneHolds()
    {
        Assert.Empty(FilingLeftOut.Nothing.Phrases([], []));
        Assert.Equal([$"Not in this packet: {Never}. Ask the agency for it."], FilingLeftOut.Nothing.Notices([]));
        Assert.Equal($", except the following, which is not in this packet: {Never}", FilingLeftOut.Nothing.Except([], []));
    }

    [Fact]
    public void WhatOneFilingLeavesOut_IsCountedByArrest_OnTheCoverAndInTheStatement()
    {
        var leftOut = new FilingLeftOut([Of("26-1", 1), Of("26-2", 2, 1), Of("26-3", 0, 2)], HasUnread: true);

        Assert.Equal(
            [
                $"Not in this packet: {Never}. Ask the agency for it.",
                "1 file of arrest 26-1 is not in this packet. Ask the records office.",
                "1 narrative and 2 files of arrest 26-2 are not in this packet. Ask the records office.",
                "2 narratives of arrest 26-3 are not in this packet. Ask the records office.",
                "Some details in the narratives of arrests 26-1, 26-4 are withheld and marked [Withheld]. Ask the records office.",
                "Narratives and files on a record that the officer who made this packet cannot read are not in it. Ask the agency for them.",
            ],
            leftOut.Notices(["26-1", "26-4"]));
        Assert.Equal(
            $", except the following, which is not in this packet: {Never}; what the checklist marks to follow: Lab report, Body-worn video; 1 file of arrest 26-1; 1 narrative and 2 files of arrest 26-2; 2 narratives of arrest 26-3; "
            + "the details marked [Withheld] in the narratives of arrests 26-1, 26-4; narratives and files on a record that I cannot read",
            leftOut.Except(["26-1", "26-4"], ["Lab report", "Body-worn video"]));
    }
}
