using Modules.Records.Application.Release.Pseudonyms;

namespace Modules.Records.Application.Tests.Release;

/// <summary>A note cut to be stored (<see cref="ScreenSubstitution.CutToStore"/>). What is never cut into, a victim's details, is <c>CaseFilingPseudonymTests</c>'.</summary>
public sealed class ScreenSubstitutionTests
{
    [Theory]
    [InlineData("0123456789", "0123456789")]
    [InlineData("01234567 9ab", "01234567\u2026")]
    [InlineData("0123456789ab", "012345678\u2026")]
    [InlineData("01234567\U0001F600bbbb", "01234567\u2026")]
    [InlineData("0123456\U0001F600bbbb", "0123456\U0001F600\u2026")]
    public void A_note_is_cut_between_words_and_never_through_a_character(string note, string stored) =>
        Assert.Equal(stored, ScreenSubstitution.Nothing.CutToStore(note, 10));
}
