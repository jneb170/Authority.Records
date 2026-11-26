using System.Text.Json;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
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
        var command = new CreatePropertyItemCommand(new PropertyItemDetails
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

    private sealed record Unmarked(string HomePhone, string Email, string LastName);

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
