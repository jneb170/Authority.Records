using System.Text.Json;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Exceptions;

namespace Modules.Records.Application.Tests.Admin;

/// <summary>
/// Roadmap 1.4 PR 6b2: the audit log's identifier lookup and its free-text rule, below the host. The search's own audit row
/// keeps the identifier only as its token, under the kind the caller chose and only a kind the lookup takes; the validator
/// holds the kinds, the date of birth's form and the message search's range; the limiter counts different identifiers per
/// user and hour.
/// </summary>
public sealed class AuditIdentifierLookupTests
{
    private sealed class KindTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) =>
            $"idt-bbbbbbbb-{AuditIdentifierTokens.Code(identifier).PadRight(24, 'c')[..24]}";
    }

    private static JsonElement Criteria(AuditLogSearchRequest request) =>
        JsonDocument.Parse(AuditCriteria.Serialize(new GetJurisdictionAuditLogsQuery(request), new KindTokenizer())).RootElement.GetProperty("Request");

    [Theory]
    [InlineData("SocialSecurityNumber", "ssn")]
    [InlineData("socialsecuritynumber", "ssn")]
    [InlineData("DateOfBirth", "dob")]
    [InlineData("Phone", "phone")]
    public void The_searchs_row_keeps_the_identifier_as_its_token_under_the_kind_chosen(string kind, string code)
    {
        var criteria = Criteria(new AuditLogSearchRequest(IdentifierKind: kind, Identifier: "123-45-6789"));

        Assert.Equal($"idt-bbbbbbbb-{code.PadRight(24, 'c')}", criteria.GetProperty("Identifier").GetString());
        Assert.Equal(kind, criteria.GetProperty("IdentifierKind").GetString(), ignoreCase: true);
        Assert.DoesNotContain("6789", criteria.ToString());
    }

    [Theory]
    [InlineData("TX ABC1234")]
    [InlineData("someone@example.org")]
    public void A_value_sent_as_the_kind_is_never_kept(string sent)
    {
        // The kind is kept, as the enumeration names it; a value sent in its place (the two fields swapped) is not.
        var criteria = Criteria(new AuditLogSearchRequest(IdentifierKind: sent, Identifier: "PlateNumber"));

        Assert.Equal(AuditCriteria.Provided, criteria.GetProperty("IdentifierKind").GetString());
        Assert.DoesNotContain(sent, criteria.ToString());
    }

    [Theory]
    [InlineData("UserName")]
    [InlineData("None")]
    [InlineData("1")]
    [InlineData("Passport")]
    [InlineData(null)]
    public void A_kind_the_lookup_does_not_take_makes_no_token_and_keeps_no_value(string? kind)
    {
        // Criteria are kept before validation: a user name's token (made with a key of its own) is never made here either.
        var criteria = Criteria(new AuditLogSearchRequest(IdentifierKind: kind, Identifier: "123-45-6789"));

        Assert.Equal(AuditCriteria.Provided, criteria.GetProperty("Identifier").GetString());
        Assert.DoesNotContain("6789", criteria.ToString());
    }

    [Fact]
    public void The_message_text_is_never_kept()
    {
        var criteria = Criteria(new AuditLogSearchRequest(SearchText: "caller 123-45-6789", FromUtc: DateTime.UtcNow.AddDays(-1), ToUtc: DateTime.UtcNow));

        Assert.Equal(AuditCriteria.Provided, criteria.GetProperty("SearchText").GetString());
    }

    [Fact]
    public void The_lookup_takes_every_kind_the_identifier_key_tokenizes_and_never_a_user_name()
    {
        // The last two are tokenized for the log of state and national lookups only (roadmap 1G.1, D18), which has a search of its
        // own: no request the audit log keeps carries them, so looking for one here could only answer "nothing", wrongly.
        Assert.Equal(
            Enum.GetValues<AuditIdentifier>().Where(k => k is not (AuditIdentifier.None or AuditIdentifier.UserName
                or AuditIdentifier.SurnameAndBirthDate or AuditIdentifier.BoatNumber)).Order(),
            AuditIdentifierLookups.Kinds.Order());
        Assert.False(AuditIdentifierLookups.TryParseKind(nameof(AuditIdentifier.UserName), out _));
        Assert.False(AuditIdentifierLookups.TryParseKind(((int)AuditIdentifier.SocialSecurityNumber).ToString(), out _));
        Assert.True(AuditIdentifierLookups.TryParseKind(" plateNUMBER ", out var plate));
        Assert.Equal(AuditIdentifier.PlateNumber, plate);
    }

    [Fact]
    public void Free_text_needs_both_ends_of_a_range_of_at_most_31_days()
    {
        var validator = new AuditLogSearchRequestValidator();
        var to = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(validator.Validate(new AuditLogSearchRequest(SearchText: "reason", FromUtc: to.AddDays(-31), ToUtc: to)).IsValid);
        // 31 days on the agency's clock across the autumn clock change are an hour longer in UTC.
        Assert.True(validator.Validate(new AuditLogSearchRequest(SearchText: "reason", FromUtc: to.AddDays(-31).AddHours(-1), ToUtc: to)).IsValid);
        Assert.False(validator.Validate(new AuditLogSearchRequest(SearchText: "reason", FromUtc: to.AddDays(-31).AddHours(-1).AddSeconds(-1), ToUtc: to)).IsValid);
        Assert.False(validator.Validate(new AuditLogSearchRequest(SearchText: "reason", ToUtc: to)).IsValid);
        Assert.False(validator.Validate(new AuditLogSearchRequest(SearchText: "reason")).IsValid);
        // No text, no range needed.
        Assert.True(validator.Validate(new AuditLogSearchRequest(SearchText: "  ")).IsValid);
    }

    [Fact]
    public void A_date_of_birth_is_looked_up_as_yyyy_MM_dd_and_Super_does_not_look_up_at_all()
    {
        var validator = new AuditLogSearchRequestValidator();
        Assert.True(validator.Validate(new AuditLogSearchRequest(IdentifierKind: "DateOfBirth", Identifier: "1980-02-29")).IsValid);
        Assert.False(validator.Validate(new AuditLogSearchRequest(IdentifierKind: "DateOfBirth", Identifier: "1981-02-29")).IsValid);
        Assert.False(validator.Validate(new AuditLogSearchRequest(IdentifierKind: "DateOfBirth", Identifier: "02/29/1980")).IsValid);
        Assert.True(validator.Validate(new AuditLogSearchRequest(IdentifierKind: "Email", Identifier: "Someone@Example.org")).IsValid);

        var super = new GetSuperAuditLogsQueryValidator().Validate(
            new GetSuperAuditLogsQuery(new AuditLogSearchRequest(IdentifierKind: "SocialSecurityNumber", Identifier: "123456789")));
        Assert.Contains(super.Errors, e => e.PropertyName == "Request.Identifier");
        Assert.Contains(super.Errors, e => e.PropertyName == "Request.IdentifierKind");
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Each_user_looks_up_so_many_different_identifiers_an_hour_and_the_same_one_again_freely()
    {
        var clock = new Clock();
        var limiter = new AuditIdentifierLookupLimiter(clock);
        var user = Guid.NewGuid();

        Assert.True(limiter.TryTake(user, "a", 2, out _));
        clock.Now += TimeSpan.FromMinutes(10);
        Assert.True(limiter.TryTake(user, "b", 2, out _));
        Assert.True(limiter.TryTake(user, "a", 2, out _));
        Assert.False(limiter.TryTake(user, "c", 2, out var wait));
        Assert.Equal(TimeSpan.FromMinutes(50), wait);
        // Another user counts their own.
        Assert.True(limiter.TryTake(Guid.NewGuid(), "c", 2, out _));

        // An hour after the first, it leaves the count, and counts anew when looked up again.
        clock.Now += TimeSpan.FromMinutes(50);
        Assert.True(limiter.TryTake(user, "c", 2, out _));
        Assert.False(limiter.TryTake(user, "a", 2, out _));
        // Lowered below the count, the wait is until enough leave the hour, not only the oldest.
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.True(limiter.TryTake(user, "d", 5, out _));
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.True(limiter.TryTake(user, "e", 5, out _));
        Assert.False(limiter.TryTake(user, "f", 2, out var lowered));
        // c, d and e are counted (b left the hour): under a limit of 2, d must leave as well as c.
        Assert.Equal(TimeSpan.FromMinutes(55), lowered);
        clock.Now += TimeSpan.FromMinutes(50);
        Assert.False(limiter.TryTake(user, "f", 2, out _));
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.True(limiter.TryTake(user, "f", 2, out _));
        // A higher limit applies at once; at 0 nothing is looked up, even one counted this hour.
        Assert.True(limiter.TryTake(user, "g", 3, out _));
        Assert.False(limiter.TryTake(user, "g", 0, out var off));
        Assert.Null(off);
    }

    [Fact]
    public void A_refusal_says_when_to_try_again_names_no_identifier_and_is_recorded_as_rejected()
    {
        var refused = new AuditLookupLimitExceededException(10, TimeSpan.FromSeconds(61));

        Assert.Contains("in 2 minutes", refused.Message);
        Assert.Contains("switched off", new AuditLookupLimitExceededException(0, null).Message);
        Assert.Equal(AuditOutcomes.Rejected, RequestExceptionClassifier.Classify(refused));
    }
}
