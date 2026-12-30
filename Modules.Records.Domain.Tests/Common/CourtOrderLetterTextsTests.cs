using System.Text.RegularExpressions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>What the letters to a court say until an agency words its own (roadmap 1.20 PR 10a, D10).</summary>
public class CourtOrderLetterTextsTests
{
    private static readonly StateProfile Texas = StateProfile.FromConfigValue("TX");
    private static readonly StateProfile Oklahoma = StateProfile.FromConfigValue("OK");

    [Fact]
    public void Every_letter_a_kinds_law_asks_for_has_a_text_and_the_law_that_asks_for_it()
    {
        var owed = CourtOrderKinds.For(Texas).SelectMany(k => k.OwesLetters ?? []).Distinct().ToList();

        Assert.NotEmpty(owed);
        Assert.All(owed, kind =>
        {
            Assert.False(string.IsNullOrWhiteSpace(Texas.DefaultCourtOrderLetterText(kind)));
            Assert.False(string.IsNullOrWhiteSpace(Texas.CourtOrderLetterAuthority(kind)));
        });
    }

    [Fact]
    public void A_default_text_fits_its_setting_and_cites_no_law()
    {
        var texts = CourtOrders.LetterKinds.Select(Texas.DefaultCourtOrderLetterText).OfType<string>().ToList();

        Assert.Equal(5, texts.Count);
        Assert.All(texts, t =>
        {
            Assert.InRange(t.Length, 1, ConfigurationKeys.MaxCourtOrderLetterLength);
            Assert.DoesNotMatch(new Regex(@"\b(art|sec|ch|section|article|chapter|Code)\b|\d", RegexOptions.IgnoreCase), t);
        });
    }

    /// <summary>One order can have records that were removed, others that were obliterated and one it lets the agency keep, and then owes both letters.</summary>
    [Fact]
    public void Neither_letter_of_an_expunction_speaks_for_every_record_the_order_covers()
    {
        Assert.Contains("the records and files that it removed under the order", CourtOrderLetterTexts.TexasReturnOfRecords);
        Assert.All([CourtOrderLetterTexts.TexasReturnOfRecords, CourtOrderLetterTexts.TexasObliteration],
            t => Assert.DoesNotContain("that are subject to the order", t));
    }

    [Fact]
    public void No_text_and_no_law_is_on_file_for_an_agency_outside_Texas() =>
        Assert.All(CourtOrders.LetterKinds, kind =>
        {
            Assert.Null(Oklahoma.DefaultCourtOrderLetterText(kind));
            Assert.Null(Oklahoma.CourtOrderLetterAuthority(kind));
        });

    [Fact]
    public void The_certificate_has_no_wording_to_set()
    {
        Assert.Null(Texas.DefaultCourtOrderLetterText(CourtOrders.CertificateLetter));
        Assert.Null(Texas.CourtOrderLetterAuthority(CourtOrders.CertificateLetter));
    }
}
