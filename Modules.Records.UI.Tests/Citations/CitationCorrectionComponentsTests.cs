using Bunit;
using FluentValidation.Results;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Citations.Queries.GetCitationCorrections;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Citations;

/// <summary>
/// The classic citation page's correction of an issued citation (the owner's decision of 30 November 2026): the reason
/// field, required while the agency says so, with the page's check and the server's refusal under it, and the history of
/// corrections, newest first, with who and why.
/// </summary>
public sealed class CitationCorrectionComponentsTests : IDisposable
{
    private readonly BunitContext _context = new();
    private static readonly Guid Me = Guid.NewGuid();

    public CitationCorrectionComponentsTests() => _context.Services.AddSingleton<IAgencyClock>(new FakeClock());

    [Fact]
    public void The_reason_is_marked_required_while_the_agency_requires_it_and_typing_binds_it()
    {
        string? typed = null;
        var field = _context.Render<CitationCorrectionReasonField>(p => p
            .Add(c => c.Required, true)
            .Add(c => c.Value, string.Empty)
            .Add(c => c.ValueChanged, v => typed = v));

        var reason = field.Find("textarea#cit-correction-reason");
        Assert.Equal("true", reason.GetAttribute("aria-required"));
        Assert.Equal("false", reason.GetAttribute("aria-invalid"));
        Assert.Equal(CitationCorrectionRules.MaxReasonLength.ToString(), reason.GetAttribute("maxlength"));
        Assert.Contains("(required)", field.Find("label[for=cit-correction-reason]").TextContent);
        Assert.Contains("a change here does not change it", field.Markup);

        reason.Input("Court date misread");
        Assert.Equal("Court date misread", typed);
    }

    [Fact]
    public void A_refused_reason_is_said_under_the_field_and_tied_to_it()
    {
        var field = _context.Render<CitationCorrectionReasonField>(p => p
            .Add(c => c.Required, false)
            .Add(c => c.Error, "Say why you are correcting this issued citation."));

        var reason = field.Find("textarea");
        Assert.Equal("false", reason.GetAttribute("aria-required"));
        Assert.Equal("true", reason.GetAttribute("aria-invalid"));
        Assert.StartsWith("cit-correction-reason-error", reason.GetAttribute("aria-describedby"));
        Assert.Equal("Say why you are correcting this issued citation.", field.Find("#cit-correction-reason-error").TextContent);
        Assert.DoesNotContain("(required)", field.Find("label").TextContent);
    }

    [Theory]
    [InlineData(true, true, "  ", true)]
    [InlineData(true, true, "Typo", false)]
    [InlineData(true, false, "", false)]
    [InlineData(false, true, "", false)]
    public void The_page_asks_before_the_round_trip_only_for_an_issued_citation_the_agency_requires_a_reason_for(
        bool issued, bool required, string reason, bool refused)
    {
        var message = CitationCorrectionReasonField.CheckBeforeSave(issued, required, reason);

        Assert.Equal(refused ? CitationCorrectionReasonField.RequiredMessage : null, message);
    }

    [Fact]
    public void The_servers_refusal_of_the_reason_goes_to_its_field_and_the_rest_to_the_page()
    {
        var (reason, others) = CitationCorrectionReasonField.SplitErrors(
        [
            new ValidationFailure("CorrectionReason", "Say why you are correcting this issued citation."),
            new ValidationFailure("CitationNum", "An issued citation keeps its citation number."),
        ]);

        Assert.Equal("Say why you are correcting this issued citation.", reason);
        Assert.Equal("An issued citation keeps its citation number.", others);
        Assert.Equal((null, null), CitationCorrectionReasonField.SplitErrors([]));
    }

    [Fact]
    public void The_page_announces_a_refused_reason_first_and_the_rest_after_it()
    {
        Assert.Equal("Say why. Number kept.", CitationCorrectionReasonField.RefusalMessage("Say why.", "Number kept."));
        Assert.Equal("Say why.", CitationCorrectionReasonField.RefusalMessage("Say why.", null));
        Assert.Equal("Number kept.", CitationCorrectionReasonField.RefusalMessage(null, "Number kept."));
    }

    [Fact]
    public async Task A_refusal_can_move_the_focus_to_the_reason()
    {
        var field = _context.Render<CitationCorrectionReasonField>(p => p.Add(c => c.Required, true));

        await field.InvokeAsync(() => field.Instance.FocusAsync().AsTask());

        _context.JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public void The_history_lists_each_correction_as_given_with_who_and_why()
    {
        var history = _context.Render<CitationCorrectionHistory>(p => p
            .Add(c => c.CurrentUserId, Me)
            .Add(c => c.Corrections, (IReadOnlyList<CitationCorrectionDto>)
            [
                new(Guid.NewGuid(), Me, "Ofc. Chen", new DateTime(2026, 11, 22, 15, 0, 0), "Court date was wrong on the copy"),
                new(Guid.NewGuid(), Guid.NewGuid(), "Sgt. Ruiz", new DateTime(2026, 11, 21, 15, 0, 0), null),
                new(Guid.NewGuid(), Guid.NewGuid(), null, new DateTime(2026, 11, 20, 15, 0, 0), "Plate"),
            ]));

        var items = history.FindAll("li");
        Assert.Equal(3, items.Count);
        Assert.Contains("2026-11-22 15:00", items[0].TextContent);
        Assert.Contains("you:", items[0].TextContent);
        Assert.Contains("Court date was wrong on the copy", items[0].TextContent);
        Assert.Contains("Sgt. Ruiz:", items[1].TextContent);
        Assert.Contains("No reason given", items[1].TextContent);
        Assert.Contains("another user:", items[2].TextContent);
    }

    [Fact]
    public void An_issued_citation_never_corrected_says_so()
    {
        var history = _context.Render<CitationCorrectionHistory>(p => p.Add(c => c.Corrections, (IReadOnlyList<CitationCorrectionDto>)[]));

        Assert.Contains("Not changed since it was issued.", history.Markup);
        Assert.Empty(history.FindAll("li"));
    }

    public void Dispose() => _context.Dispose();

    /// <summary>Formats as given (UTC), in the page's pattern.</summary>
    private sealed class FakeClock : IAgencyClock
    {
        public DateTime Today => new(2026, 11, 30);
        public DateTime Now => Today.AddHours(9);
        public TimeZoneInfo TimeZone => TimeZoneInfo.Utc;
        public LocalTimeEntryPolicy EntryPolicy => LocalTimeEntryPolicy.Default;
        public string TimePattern => "HH:mm";
        public string DateTimePattern => "yyyy-MM-dd HH:mm";
        public Task EnsureLoadedAsync() => Task.CompletedTask;
        public void Reset() { }
        public DateTime ToAgencyTime(DateTime utc) => utc;
        public DateTime ToUtc(DateTime agencyLocal) => agencyLocal;
        public string Format(DateTime utc, string format, bool withZone = false) => utc.ToString(format);
        public string Format(DateTime? utc, string format, bool withZone = false, string empty = "") => utc?.ToString(format) ?? empty;
        public string ZoneLabel(DateTime agencyLocal) => "UTC";
        public LocalTimeEntryResult ReadEntry(DateTime agencyLocal, AmbiguousTimeChoice? choice) => throw new NotSupportedException();
        public AmbiguousTimeChoice? EntryChoice(DateTime agencyLocal, AmbiguousTimeChoice? choice) => null;
        public string FormatRecordTime(DateTime utc, short? offsetMinutes, string? timeZoneId, string format) => utc.ToString(format);
        public string FormatWallClock(DateTime wallClock, string? storedZoneLabel, string format) => wallClock.ToString(format);
    }
}
