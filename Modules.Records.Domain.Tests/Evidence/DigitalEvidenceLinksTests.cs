using Modules.Records.Domain.Common;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Evidence;

/// <summary>The addresses of the agency's digital evidence systems and the links built from them (roadmap 1.11, D22).</summary>
public sealed class DigitalEvidenceLinksTests
{
    private const string PathTemplate = "https://video.example.gov/evidence/{id}/view";
    private const string QueryTemplate = "https://video.example.gov:8443/open?item={id}&tab=info";

    [Theory]
    [InlineData(PathTemplate, "AX-1234", "https://video.example.gov/evidence/AX-1234/view")]
    [InlineData(QueryTemplate, "AX-1234", "https://video.example.gov:8443/open?item=AX-1234&tab=info")]
    [InlineData("https://dems/{id}", "7", "https://dems/7")]
    [InlineData("https://10.1.2.3/{id}", "7", "https://10.1.2.3/7")]
    public void The_id_goes_where_the_template_says(string template, string id, string link)
    {
        Assert.Null(DigitalEvidenceLinks.TemplateProblem(template));
        Assert.Equal(link, DigitalEvidenceLinks.BuildLink(template, id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://video.example.gov/{id}")]
    [InlineData("javascript:alert('{id}')")]
    [InlineData("data:text/html,{id}")]
    [InlineData("ftp://video.example.gov/{id}")]
    [InlineData("//video.example.gov/{id}")]
    [InlineData("video.example.gov/{id}")]
    [InlineData("{id}")]
    [InlineData("https:{id}")]
    [InlineData("https://{id}")]                                     // the id would be the host
    [InlineData("https://{id}.example.gov/view")]                    // or part of it
    [InlineData("https://video.example.gov{id}/view")]
    [InlineData("https://video.example.gov:{id}/view")]              // or the port
    [InlineData("https://{id}@video.example.gov/view")]              // or the user
    [InlineData("https://video.example.gov/view")]                   // no id
    [InlineData("https://video.example.gov/{id}/{id}")]              // twice
    [InlineData("https://video.example.gov/{ID}")]
    [InlineData("https://video.example.gov/{id}/{other}")]
    [InlineData("https://video.example.gov/{{id}}")]
    [InlineData("https://video.example.gov@evil.example/{id}")]      // the host is after the @
    [InlineData("https://video.example.gov\\@evil.example/{id}")]
    [InlineData("https://video.example.gov/#/evidence/{id}")]
    [InlineData("https://video.example.gov/{id}#top")]
    [InlineData("https://video.example.gov/a b/{id}")]
    [InlineData("https://video.example.gov/\t{id}")]
    [InlineData("https://video.example.gov/\"{id}")]
    [InlineData("https://video.example.gov/<{id}>")]
    [InlineData("https://vid\u0435o.example.gov/{id}")]              // a Cyrillic letter that looks Latin
    [InlineData("https:///{id}")]
    [InlineData("https://.example.gov/{id}")]
    [InlineData("https://-video.example.gov/{id}")]
    [InlineData("https://video.example.gov:/{id}")]
    [InlineData("https://video.example.gov:99999/{id}")]
    [InlineData("https://video.example.gov:+443/{id}")]
    [InlineData("https://[::1]/{id}")]
    [InlineData("https://video.example.gov/../{id}")]
    [InlineData("https://video.example.gov/%2E%2e/{id}")]
    public void A_template_that_is_not_https_to_a_host_the_agency_wrote_out_is_refused_and_builds_no_link(string? template)
    {
        Assert.NotNull(DigitalEvidenceLinks.TemplateProblem(template));
        Assert.Null(DigitalEvidenceLinks.BuildLink(template, "AX-1234"));
        // Nor through the setting, had such a value been stored.
        var stored = $"BodyWornCamera={template}";
        Assert.False(DigitalEvidenceLinks.TryParse(stored, out _, out var error));
        Assert.NotNull(error);
        Assert.Null(DigitalEvidenceLinks.LinkFor(DigitalEvidenceLinks.FromSetting(stored), "BodyWornCamera", "AX-1234"));
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a?x=1")]
    [InlineData("a#top")]
    [InlineData("a&item=other")]
    [InlineData("user@evil.example")]
    [InlineData("a%2Fb")]
    [InlineData("a\nb")]
    [InlineData("a\\b")]
    [InlineData("a b+c")]
    [InlineData("javascript:alert(1)")]
    [InlineData("\"><script>alert(1)</script>")]
    [InlineData("{id}")]
    [InlineData("\u202Egpj.exe")]
    [InlineData("vídeo-Ω")]
    public void An_id_is_encoded_and_never_changes_the_host_the_path_or_the_query(string id)
    {
        foreach (var template in new[] { PathTemplate, QueryTemplate })
        {
            var expected = new Uri(template.Replace("{id}", "x", StringComparison.Ordinal));
            var link = DigitalEvidenceLinks.BuildLink(template, id);
            Assert.NotNull(link);
            var built = new Uri(link);
            Assert.Equal((expected.Scheme, expected.Host, expected.Port, "", ""), (built.Scheme, built.Host, built.Port, built.UserInfo, built.Fragment));
            // The same number of path segments and of query parameters, and the id alone in its place, whole.
            Assert.Equal(expected.Segments.Length, built.Segments.Length);
            Assert.Equal(expected.Query.Count(c => c == '&'), built.Query.Count(c => c == '&'));
            var (before, after) = (template[..template.IndexOf("{id}", StringComparison.Ordinal)], template[(template.IndexOf("{id}", StringComparison.Ordinal) + 4)..]);
            Assert.StartsWith(before, link, StringComparison.Ordinal);
            Assert.EndsWith(after, link, StringComparison.Ordinal);
            var placed = link[before.Length..^after.Length];
            Assert.All(placed, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '%' or '-' or '.' or '_' or '~', $"'{c}' was not encoded in {link}"));
            Assert.Equal(id, Uri.UnescapeDataString(placed));
        }
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("  ..  ")]
    [InlineData("%2e%2e")]
    [InlineData("../../admin")]
    [InlineData("..\\admin")]
    [InlineData("a/../b")]
    [InlineData("a/.")]
    [InlineData("..%2fadmin")]
    [InlineData("a%2f%2e%2e%2f%2e%2e%2fadmin")]
    [InlineData("/evil.example")]
    [InlineData("//evil.example")]
    [InlineData("%2f%2fevil.example")]
    [InlineData("https://evil.example/x")]
    public void An_id_with_a_step_in_it_builds_no_link_since_a_server_may_decode_it_before_it_reads_the_path(string id)
    {
        foreach (var template in new[] { "https://video.example.gov/{id}", "https://video.example.gov/evidence/{id}", PathTemplate, QueryTemplate })
            Assert.Null(DigitalEvidenceLinks.BuildLink(template, id));
    }

    [Theory]
    [InlineData("https://1/{id}")]
    [InlineData("https://0x7f.1/{id}")]
    [InlineData("https://2130706433/{id}")]
    [InlineData("https://10.0.300.1/{id}")]
    [InlineData("https://10.0.0.010/{id}")]
    [InlineData("https://video.1/{id}")]
    [InlineData("https://video.example.gov/files/a%{id}")] // 2F../admin would finish the escape
    [InlineData("https://video.example.gov/files/a%2{id}")]
    [InlineData("https://video.example.gov/{id}?q=100%")]
    public void A_host_or_an_escape_that_could_come_out_as_something_else_is_refused(string template)
        => Assert.NotNull(DigitalEvidenceLinks.TemplateProblem(template));

    [Fact]
    public void A_server_on_the_agencys_network_may_be_named_by_its_address()
        => Assert.Equal("https://10.20.0.5:8443/v/AX-1", DigitalEvidenceLinks.BuildLink("https://10.20.0.5:8443/v/{id}", "AX-1"));

    [Theory]
    [InlineData("https://video.example.gov/evidence/.{id}", ".")]
    [InlineData("https://video.example.gov/evidence/%2E{id}/x", ".")]
    public void Nor_does_one_that_completes_a_step_the_template_began(string template, string id)
        => Assert.Null(DigitalEvidenceLinks.BuildLink(template, id));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_id_builds_no_link(string? id) => Assert.Null(DigitalEvidenceLinks.BuildLink(PathTemplate, id));

    [Fact]
    public void The_setting_holds_one_template_per_system_and_a_system_with_none_gets_no_link()
    {
        var value = $" BodyWornCamera = {PathTemplate} | In-car, main = HTTPS://video.example.gov:8443/open?item={{id}}&tab=info |";
        Assert.True(DigitalEvidenceLinks.TryParse(value, out var templates, out var error), error);
        Assert.Equal([("BodyWornCamera", PathTemplate), ("In-car, main", QueryTemplate)], templates);

        // The stored form reads back as itself.
        var written = DigitalEvidenceLinks.Write(templates);
        Assert.Equal($"BodyWornCamera={PathTemplate}|In-car, main={QueryTemplate}", written);
        Assert.True(DigitalEvidenceLinks.TryParse(written, out var again, out _));
        Assert.Equal(templates, again);

        Assert.Equal("https://video.example.gov/evidence/7/view", DigitalEvidenceLinks.LinkFor(templates, "bodyworncamera", "7"));
        Assert.Null(DigitalEvidenceLinks.LinkFor(templates, "Photographs", "7"));
        Assert.Null(DigitalEvidenceLinks.LinkFor([], "BodyWornCamera", "7"));
    }

    [Theory]
    [InlineData("None")]
    [InlineData(" none ")]
    public void None_maps_no_system(string value)
    {
        Assert.True(DigitalEvidenceLinks.TryParse(value, out var templates, out _));
        Assert.Empty(templates);
        Assert.Equal(DigitalEvidenceLinks.None, DigitalEvidenceLinks.Write(templates));
    }

    [Fact]
    public void A_value_that_names_a_system_twice_or_not_at_all_or_is_too_long_is_refused_and_reads_as_no_templates()
    {
        string[] refused =
        [
            "", "BodyWornCamera", $"={PathTemplate}", PathTemplate.Replace("=", "", StringComparison.Ordinal),
            $"A={PathTemplate}|a={QueryTemplate}", $"{new string('s', DigitalEvidenceLinks.MaxSystemLength + 1)}={PathTemplate}",
            $"A=https://video.example.gov/{new string('p', DigitalEvidenceLinks.MaxValueLength)}/{{id}}",
            // One bad template refuses them all: a list half read would show some links and hide why the others are missing.
            $"A={PathTemplate}|B=http://video.example.gov/{{id}}",
        ];
        Assert.All(refused, value =>
        {
            Assert.False(DigitalEvidenceLinks.TryParse(value, out var templates, out var error), value);
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.Empty(templates);
            Assert.Empty(DigitalEvidenceLinks.FromSetting(value));
        });
        Assert.Empty(DigitalEvidenceLinks.FromSetting(null));
    }

    [Fact]
    public void The_starter_lists_hold_the_specifications_systems_and_the_same_in_every_state()
    {
        Assert.Equal(["Body-worn camera", "In-car video", "Interview room", "Phone extraction", "Photographs"],
            PicklistDefaults.For(PicklistTypes.DigitalEvidenceSystem).Select(d => d.Label));
        Assert.Equal(11, PicklistDefaults.For(PicklistTypes.DigitalEvidenceCategory).Count);
        Assert.Equal(PicklistDefaults.For(PicklistTypes.DigitalEvidenceCategory),
            PicklistDefaults.For(PicklistTypes.DigitalEvidenceCategory, StateProfile.FromConfigValue("CO")));
    }
}
