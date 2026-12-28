using System.Text.Json;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// Roadmap 1.4, CJIS AU-3(3): what <see cref="AuditCriteria"/> writes for values nobody marked. A value of a type from
/// another assembly is never walked, an identifier-named value is masked by its name, and a tokenized date of birth or
/// phone number is never written as given.
/// </summary>
public sealed class AuditCriteriaTests
{
    [Fact]
    public void A_domain_record_inside_a_request_is_not_recorded()
    {
        // PropertyItemDetails is a Domain record, which cannot carry [AuditRedact]: its serial number must not come out.
        // (The property commands now take an Application input with tokens; any request holding a Domain record is meant.)
        var command = new HoldsADomainRecord(new PropertyItemDetails
        {
            PropertyDescriptionCode = "13",
            SerialNumberState = PropertySerialStates.Known,
            SerialNumber = "C02XK1234",
            OwnerAppliedNumber = "TX12345678",
        });

        var json = AuditCriteria.Serialize(command, new NoAuditIdentifierTokenizer());

        Assert.DoesNotContain("C02XK1234", json);
        Assert.DoesNotContain("TX12345678", json);
        Assert.Equal(AuditCriteria.NotRecorded, JsonDocument.Parse(json).RootElement.GetProperty("Details").GetString());
    }

    [Fact]
    public void An_identifier_named_value_without_the_attribute_is_masked_by_its_name()
    {
        var json = AuditCriteria.Serialize(new Unmarked("512-555-0147", "jane@example.com", "Smith"), new NoAuditIdentifierTokenizer());

        var criteria = JsonDocument.Parse(json).RootElement;
        Assert.Equal(AuditCriteria.Provided, criteria.GetProperty("HomePhone").GetString());
        Assert.Equal(AuditCriteria.Provided, criteria.GetProperty("Email").GetString());
        // A name is kept: who searched for which name is what the trail is for.
        Assert.Equal("Smith", criteria.GetProperty("LastName").GetString());
    }

    [Fact]
    public void A_phone_and_a_date_of_birth_are_tokenized_by_kind_never_written_as_given()
    {
        var tokenizer = new RecordingTokenizer();
        var query = new FindNameMatchesQuery(
            NameType: NameTypes.Person, LastOrBusinessName: "Doyle", FirstName: "Kevin",
            DateOfBirth: new DateTime(1985, 3, 7), Phone: "512-555-0147");

        var json = AuditCriteria.Serialize(query, tokenizer);

        Assert.DoesNotContain("512-555-0147", json);
        Assert.DoesNotContain("1985-03-07", json);
        Assert.Contains((AuditIdentifier.Phone, "512-555-0147"), tokenizer.Calls);
        Assert.Contains((AuditIdentifier.DateOfBirth, "1985-03-07"), tokenizer.Calls);
        var criteria = JsonDocument.Parse(json).RootElement;
        Assert.Equal("token:Phone", criteria.GetProperty("Phone").GetString());
        Assert.Equal("token:DateOfBirth", criteria.GetProperty("DateOfBirth").GetString());
    }

    [Theory]
    [InlineData("212-55-1234", "[SSN]")]
    [InlineData("212 55 1234", "[SSN]")]
    // A bare nine-digit run is always taken as an SSN, even where it might be a record number.
    [InlineData("212551234", "[SSN]")]
    [InlineData("(512) 555-0147", "[PHONE]")]
    [InlineData("512.555.0147", "[PHONE]")]
    [InlineData("5125550147", "[PHONE]")]
    [InlineData("+1 512-555-0147", "[PHONE]")]
    [InlineData("Smith 24-000123 CFS-77", "Smith 24-000123 CFS-77")]
    [InlineData("10023", "10023")]
    [InlineData("1234567890123", "1234567890123")]
    [InlineData("Doyle 212-55-1234 call 5125550147", "Doyle [SSN] call [PHONE]")]
    // Separators a number copied from a PDF or a signature carries: en dash, non-breaking hyphen, no-break space, dot, slash.
    [InlineData("212\u201355\u20131234", "[SSN]")]
    [InlineData("212\u201155\u20111234", "[SSN]")]
    [InlineData("212\u00A055\u00A01234", "[SSN]")]
    [InlineData("212.55.1234", "[SSN]")]
    [InlineData("212/55/1234", "[SSN]")]
    [InlineData("(512) 555\u20130147", "[PHONE]")]
    [InlineData("512\u00A0555\u00A00147", "[PHONE]")]
    [InlineData("512/555-0147", "[PHONE]")]
    // Full-width digits.
    [InlineData("\uFF12\uFF11\uFF12\uFF15\uFF15\uFF11\uFF12\uFF13\uFF14", "[SSN]")]
    // A ZIP+4 is not an SSN.
    [InlineData("78701-1234", "78701-1234")]
    public void Free_text_keeps_the_words_and_masks_ssn_and_phone_shapes(string typed, string kept) =>
        Assert.Equal(kept, AuditCriteria.ScrubFreeText(typed, new NoAuditIdentifierTokenizer()));

    [Fact]
    public void Free_text_tokenizes_what_it_masks_by_its_digits_and_kind()
    {
        var tokenizer = new RecordingTokenizer();

        var kept = AuditCriteria.ScrubFreeText("212-55-1234 / (512) 555-0147", tokenizer);

        Assert.Equal("[SSN:token:SocialSecurityNumber] / [PHONE:token:Phone]", kept);
        Assert.Equal([(AuditIdentifier.SocialSecurityNumber, "212551234"), (AuditIdentifier.Phone, "5125550147")], tokenizer.Calls);
    }

    [Fact]
    public void A_full_width_ssn_is_tokenized_by_its_digits()
    {
        var tokenizer = new RecordingTokenizer();

        AuditCriteria.ScrubFreeText("\uFF12\uFF11\uFF12-55-1234", tokenizer);

        Assert.Equal([(AuditIdentifier.SocialSecurityNumber, "212551234")], tokenizer.Calls);
    }

    [Fact]
    public void A_run_across_the_length_cut_is_masked_whole()
    {
        var term = new string('a', 191) + " 212551234 tail";

        var json = AuditCriteria.Serialize(
            new Modules.Records.Application.Incidents.Queries.SearchIncidents.SearchIncidentsQuery(term),
            new NoAuditIdentifierTokenizer());

        Assert.DoesNotContain("2125", json);
        Assert.DoesNotContain("1255", json);
    }

    [Fact]
    public void A_search_term_keeps_its_words_but_not_an_ssn_typed_into_it()
    {
        var json = AuditCriteria.Serialize(
            new Modules.Records.Application.Incidents.Queries.SearchIncidents.SearchIncidentsQuery("Doyle 212551234"),
            new NoAuditIdentifierTokenizer());

        Assert.Equal("Doyle [SSN]", JsonDocument.Parse(json).RootElement.GetProperty("Term").GetString());
    }

    [Fact]
    public void Unmarked_text_is_scrubbed_as_typed_text_so_the_criteria_fail_closed()
    {
        // A filter named like nothing in particular: its name cannot say whether a user typed an SSN into it.
        var json = AuditCriteria.Serialize(new Filters("Smith 123-45-6789", "Expires", ["Open", "512 555 0147"]),
            new NoAuditIdentifierTokenizer());
        var root = JsonDocument.Parse(json).RootElement;

        Assert.Equal("Smith [SSN]", root.GetProperty("Remark").GetString());
        Assert.Equal(["Open", "[PHONE]"], root.GetProperty("Labels").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void Text_marked_to_keep_reads_as_given_but_is_still_scrubbed()
    {
        // A caller sets a "code" or a sort key too (GET /api/v1/property?propertyDescriptionCode=123456789), and the
        // criteria are kept before validation runs: the attribute cannot promise what the value holds.
        var code = JsonDocument.Parse(AuditCriteria.Serialize(new Filters(null, "Expires", null), new NoAuditIdentifierTokenizer()));
        var typed = JsonDocument.Parse(AuditCriteria.Serialize(new Filters(null, "123-45-6789", null), new NoAuditIdentifierTokenizer()));

        Assert.Equal("Expires", code.RootElement.GetProperty("SortField").GetString());
        Assert.Equal("[SSN]", typed.RootElement.GetProperty("SortField").GetString());
    }

    [Fact]
    public void An_id_written_as_text_is_kept_whole()
    {
        // About one GUID in 34 holds a nine- or ten-digit run in its last group.
        const string userId = "6727b50c-bbac-4395-a6e8-a0643870660e";

        var json = AuditCriteria.SerializeArguments([("userId", userId)], new NoAuditIdentifierTokenizer());

        Assert.Equal(userId, JsonDocument.Parse(json).RootElement.GetProperty("UserId").GetString());
        Assert.Equal("Smith [PHONE]", JsonDocument.Parse(AuditCriteria.SerializeArguments(
            [("remark", "Smith 0643870660")], new NoAuditIdentifierTokenizer())).RootElement.GetProperty("Remark").GetString());
        // Only the hyphenated form: 32 bare hex characters are text like any other.
        Assert.Equal("aaaa[SSN]aaaaaaaaaaaaaaaaaaa", JsonDocument.Parse(AuditCriteria.SerializeArguments(
            [("remark", "aaaa123456789aaaaaaaaaaaaaaaaaaa")], new NoAuditIdentifierTokenizer())).RootElement.GetProperty("Remark").GetString());
        // And a report's choice of an agency's layer (roadmap 1.12), which holds such an id; nothing typed beside one.
        Assert.Equal("layer:aaaa123456789aaaaaaaaaaaaaaaaaaa", JsonDocument.Parse(AuditCriteria.SerializeArguments(
            [("rows", "layer:aaaa123456789aaaaaaaaaaaaaaaaaaa")], new NoAuditIdentifierTokenizer())).RootElement.GetProperty("Rows").GetString());
        Assert.Equal("layer:aaaa[SSN]aaaaaaaaaaaaaaaaaaa x", JsonDocument.Parse(AuditCriteria.SerializeArguments(
            [("rows", "layer:aaaa123456789aaaaaaaaaaaaaaaaaaa x")], new NoAuditIdentifierTokenizer())).RootElement.GetProperty("Rows").GetString());
    }

    [Fact]
    public void An_arguments_phone_number_and_e_mail_address_are_their_tokens()
    {
        // 1.4 PR 5b: an account's phone number (AccountChangeReader) and e-mail address are tokens; a password "provided".
        var tokenizer = new RecordingTokenizer();

        var json = JsonDocument.Parse(AuditCriteria.SerializeArguments(
            [("phoneNumber", "512-555-0147"), ("email", "jane@example.com"), ("newPassword", "hunter2")], tokenizer)).RootElement;

        Assert.Contains((AuditIdentifier.Phone, "512-555-0147"), tokenizer.Calls);
        Assert.Contains((AuditIdentifier.Email, "jane@example.com"), tokenizer.Calls);
        Assert.DoesNotContain(tokenizer.Calls, c => c.Item2 == "hunter2");
        Assert.Equal(AuditCriteria.Provided, json.GetProperty("NewPassword").GetString());
        Assert.DoesNotContain("0147", json.GetRawText());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(150)]
    [InlineData(170)]
    [InlineData(180)]
    [InlineData(195)]
    public void Typed_text_cut_to_its_length_never_keeps_part_of_a_token(int lead)
    {
        // 1.4 PR 5b: a token is longer than the run it replaces, so a cut can fall inside one. It falls before it instead.
        var typed = new string('x', lead) + " 212-55-1234 and 512-555-0147 " + new string('y', 300);

        foreach (IAuditIdentifierTokenizer tokenizer in new IAuditIdentifierTokenizer[] { new FixedTokenizer(), new NoAuditIdentifierTokenizer() })
        {
            var kept = JsonDocument.Parse(AuditCriteria.SerializeArguments([("remark", typed)], tokenizer))
                .RootElement.GetProperty("Remark").GetString()!;

            Assert.EndsWith("…", kept);
            Assert.True(kept.Length <= 201, kept);
            var open = kept.LastIndexOf('[');
            Assert.True(open < 0 || kept.IndexOf(']', open) > open, $"A run's replacement was cut: {kept}");
            Assert.DoesNotContain("1234", kept);
            Assert.DoesNotContain("0147", kept);
        }
    }

    private sealed class FixedTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) => "idt-bbbbbbbb-" + new string(identifier == AuditIdentifier.Phone ? 'c' : 'd', 24);
    }

    [Fact]
    public void Two_reads_that_differ_only_in_a_masked_list_are_told_apart()
    {
        // The comparison digest once turned any list into its type name, so these would have coalesced as one read.
        var first = AuditCriteria.SerializeForComparison(new Filters(null, null, ["Open"]));
        var second = AuditCriteria.SerializeForComparison(new Filters(null, null, ["Closed"]));

        Assert.NotEqual(first, second);
        Assert.Equal(first, AuditCriteria.SerializeForComparison(new Filters(null, null, ["Open"])));
    }

    private sealed record Filters(string? Remark, [property: AuditKeep] string? SortField, IReadOnlyList<string>? Labels);

    private sealed record Unmarked(string HomePhone, string Email, string LastName);

    private sealed record HoldsADomainRecord(PropertyItemDetails Details);

    private sealed class RecordingTokenizer : IAuditIdentifierTokenizer
    {
        public List<(AuditIdentifier, string)> Calls { get; } = [];

        public string? Tokenize(AuditIdentifier identifier, string value)
        {
            Calls.Add((identifier, value));
            return $"token:{identifier}";
        }
    }
}
