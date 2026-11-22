using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Tests.Matching;

public sealed class SoundexTests
{
    // Reference values from the NARA description of American Soundex.
    [Theory]
    [InlineData("Robert", "R163")]
    [InlineData("Rupert", "R163")]
    [InlineData("Rubin", "R150")]
    [InlineData("Ashcraft", "A261")] // S and C either side of H count once
    [InlineData("Ashcroft", "A261")]
    [InlineData("Tymczak", "T522")]
    [InlineData("Pfister", "P236")]  // P and F share a code with the first letter
    [InlineData("Honeyman", "H555")]
    [InlineData("Lee", "L000")]
    [InlineData("o'brien", "O165")]
    public void Encode_MatchesReferenceValues(string name, string expected) =>
        Assert.Equal(expected, Soundex.Encode(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("123 -")]
    public void Encode_IsEmpty_WhenThereAreNoLetters(string? value) =>
        Assert.Equal(string.Empty, Soundex.Encode(value));
}
