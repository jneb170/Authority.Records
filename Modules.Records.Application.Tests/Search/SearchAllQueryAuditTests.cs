using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Search;

namespace Modules.Records.Application.Tests.Search;

/// <summary>
/// Roadmap 1.14, D16: the term stays readable in the audit row with SSN-shaped runs made tokens, its plate, VIN or
/// serial and date-of-birth readings are written as tokens beside it, and no log line holds it; the organization type
/// filter (PR 6) is a code, kept as it is.
/// </summary>
public sealed class SearchAllQueryAuditTests
{
    [Fact]
    public void The_term_is_kept_readable_but_an_ssn_shaped_run_is_not()
    {
        var criteria = AuditCriteria.Serialize(new SearchAllQuery("Garcia 123-45-6789"), new KindTokenizer());
        Assert.Contains("Garcia", criteria);
        Assert.DoesNotContain("6789", criteria);
    }

    [Fact]
    public void A_plate_vin_and_date_of_birth_reading_are_written_as_tokens()
    {
        var plate = AuditCriteria.Serialize(new SearchAllQuery("ZZZ 9991"), new KindTokenizer());
        Assert.Contains("token-PlateNumber", plate);
        Assert.Contains("token-SerialNumber", plate); // ZZZ9991 is a VIN suffix and a serial too

        var dateOfBirth = AuditCriteria.Serialize(new SearchAllQuery("Garcia 3/14/1988"), new KindTokenizer());
        Assert.Contains("token-DateOfBirth", dateOfBirth);
        Assert.DoesNotContain("token-PlateNumber", dateOfBirth);
    }

    [Fact]
    public void A_name_alone_has_no_number_tokens()
    {
        var request = new SearchAllQuery("Garcia Lopez Maria");
        Assert.Null(request.PlateToken);
        Assert.Null(request.SerialToken);
        Assert.Null(request.DateOfBirthToken);
    }

    [Fact]
    public void A_refused_term_has_no_readings() => Assert.Null(new SearchAllQuery("a b c").PlateToken);

    [Fact]
    public void The_log_line_holds_the_kind_and_paging_but_not_the_term()
    {
        var logged = new SearchAllQuery("ZZZ9991 Garcia", "Vehicle", 2, 50).ToString();
        Assert.DoesNotContain("ZZZ", logged);
        Assert.DoesNotContain("Garcia", logged);
        Assert.Contains("Vehicle", logged);
    }

    [Fact]
    public void The_organization_type_filter_is_kept_readable_as_a_code_and_in_the_log_line()
    {
        var request = new SearchAllQuery("Plano", SearchKinds.Organization, 1, 50, "School");
        var criteria = AuditCriteria.Serialize(request, new KindTokenizer());
        Assert.Contains("\"OrganizationType\":\"School\"", criteria);
        Assert.Contains("OrganizationType = School", request.ToString());
        Assert.DoesNotContain("Plano", request.ToString());
    }

    [Fact]
    public void A_row_names_its_record_and_a_case_by_its_id_alone()
    {
        var id = Guid.NewGuid();
        Assert.Equal(new AuditSubject(AuditSubjects.Incident, id, 14583),
            new SearchResultItemDto(SearchKinds.Incident, id, 14583, "26-004583", [], null, "Open", "Record number").GetAuditSubject());
        Assert.Equal(AuditSubject.ById(AuditSubjects.Case, id),
            new SearchResultItemDto(SearchKinds.Case, id, 14583, "26-004583", [], null, "Open", "Record number").GetAuditSubject());
        Assert.Equal(AuditSubjects.PropertyItem, SearchKinds.AuditSubjectType(SearchKinds.Property));
        Assert.Equal(AuditSubjects.Name, SearchKinds.AuditSubjectType(SearchKinds.Organization));
    }

    private sealed class KindTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) => $"token-{identifier}";
    }
}
