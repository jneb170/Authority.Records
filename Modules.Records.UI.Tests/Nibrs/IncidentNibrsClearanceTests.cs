using System.Reflection;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Nibrs;

/// <summary>
/// The exceptional clearance in the incident's NIBRS section (roadmap 1.2, PR 7a). Only a holder of incident.clear is
/// offered a change, and only while the incident may still change. A change the server would refuse (the case still
/// open, or the reader works it without self-approval) is not offered, and the section says why. A refused save is
/// shown on the clearance form, which stays open.
/// </summary>
public sealed class IncidentNibrsClearanceTests : IDisposable
{
    private static readonly Guid IncidentId = Guid.NewGuid();

    private readonly BunitContext _context = new();
    private readonly FakeNibrs _nibrs = new();
    private readonly FakeUser _user = new();

    public IncidentNibrsClearanceTests()
    {
        _context.Services.AddSingleton<IIncidentNibrsService>(_nibrs);
        _context.Services.AddSingleton<ICurrentUserContext>(_user);
        _context.Services.AddSingleton<IAgencyClock>(new FakeClock());
        _context.Services.AddSingleton<INibrsReportService>(new NoReports());
        // The name search the victim and offender forms open; never opened here.
        _context.Services.AddSingleton(DispatchProxy.Create<INameService, Unused>());
    }

    private static IncidentNibrsDto Data(string? clearance = null, string? setRefusal = null, string? removeRefusal = null,
        IncidentNibrsTexasDto? texas = null, IReadOnlyList<IncidentArresteeDto>? arrestees = null, IReadOnlyList<NibrsFinding>? findings = null) =>
        new(IncidentId, [], [], [], findings ?? [], [],
            new IncidentNibrsAdministrativeDto("TX0000000", "TX", false, false, null,
                clearance, clearance is null ? null : new DateOnly(2026, 11, 2),
                ClearanceSetRefusal: setRefusal, ClearanceRemoveRefusal: removeRefusal),
            arrestees ?? [], texas);

    private IRenderedComponent<IncidentNibrsSection> Render(IncidentNibrsDto data, bool mayChange = true, bool canModify = false)
    {
        _nibrs.Data = data;
        return _context.Render<IncidentNibrsSection>(p => p
            .Add(c => c.IncidentId, IncidentId)
            .Add(c => c.CanModify, canModify)
            .Add(c => c.ClearanceMayChange, mayChange));
    }

    private static IncidentNibrsTexasDto Texas(bool? familyViolenceOverride = null) =>
        new(new TexasFamilyViolenceIndicator(true, true, familyViolenceOverride, "A victim's relationship to an offender is SE."), [], OffersSexualAssault: true);

    private static string[] ClearanceButtons(IRenderedComponent<IncidentNibrsSection> section) =>
        section.Find("[data-testid=nibrs-exceptional-clearance]").QuerySelectorAll("button")
            .Select(b => b.GetAttribute("aria-label") ?? b.TextContent.Trim()).ToArray();

    [Fact]
    public void Only_a_holder_of_incident_clear_is_offered_a_change_while_the_incident_may_change()
    {
        _user.Permissions = [Permissions.IncidentRead];
        Assert.Empty(ClearanceButtons(Render(Data())));
        Assert.Empty(ClearanceButtons(Render(Data("B"))));

        _user.Permissions = [Permissions.IncidentRead, Permissions.IncidentClear];
        Assert.Equal(["Clear exceptionally"], ClearanceButtons(Render(Data())));
        // "Change" and "Remove" alone would not say what they act on.
        Assert.Equal(["Change the exceptional clearance", "Remove the exceptional clearance"], ClearanceButtons(Render(Data("B"))));
        Assert.Empty(ClearanceButtons(Render(Data("B"), mayChange: false)));
    }

    [Fact]
    public void A_change_the_server_would_refuse_is_not_offered_and_the_section_says_why()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.IncidentClear];
        const string open = "Incident 2026-0001 has a case that is still open, so its exceptional clearance is set by closing the case.";
        const string own = "You are the investigator on this incident's case, so someone else changes its exceptional clearance.";

        var section = Render(Data(setRefusal: open));
        Assert.Empty(ClearanceButtons(section));
        Assert.Contains(open, section.Find("[data-testid=nibrs-clearance-refused]").TextContent);

        // A reopened case: the clearance can still be removed, not changed.
        section = Render(Data("B", setRefusal: open));
        Assert.Equal(["Remove the exceptional clearance"], ClearanceButtons(section));
        Assert.Contains(open, section.Find("[data-testid=nibrs-clearance-refused]").TextContent);

        // The case's own investigator: both refused for the same reason, said once.
        section = Render(Data("B", setRefusal: own, removeRefusal: own));
        Assert.Empty(ClearanceButtons(section));
        Assert.Equal(own, section.Find("[data-testid=nibrs-clearance-refused]").TextContent.Trim());

        Assert.Empty(Render(Data()).FindAll("[data-testid=nibrs-clearance-refused]"));
    }

    [Fact]
    public void A_refused_save_is_shown_on_the_clearance_form_and_a_saved_one_reloads_the_section()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.IncidentClear];
        var section = Render(Data());
        var loads = _nibrs.Loads;

        section.Find("[data-testid=nibrs-exceptional-clearance] button").Click();
        // Focus moves into the form, as the button that opened it is gone.
        _context.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(section.Find("#nibrs-clearance-code"));
        section.Find("#nibrs-clearance-code").Change("B");
        section.Find("#nibrs-clearance-conditions").Change(true);
        section.Find("#nibrs-clearance-reason").Change("The district attorney declined in writing.");
        _nibrs.Failure = new InvalidOperationException("The incident is cleared by arrest on an earlier date (FBI error 071).");
        section.Find("[data-testid=nibrs-clearance-form] button.btn-primary").Click();

        Assert.Contains("FBI error 071", section.Find("[data-testid=nibrs-clearance-error]").TextContent);
        Assert.Single(section.FindAll("[data-testid=nibrs-clearance-form]"));
        Assert.Empty(_nibrs.Cleared);
        // A refusal often means something changed since the page loaded: the section is read again.
        Assert.True(_nibrs.Loads > loads);
        loads = _nibrs.Loads;

        _nibrs.Failure = null;
        section.Find("[data-testid=nibrs-clearance-form] button.btn-primary").Click();

        var (code, date, confirmed, reason) = Assert.Single(_nibrs.Cleared);
        Assert.Equal(("B", FakeClock.AgencyToday, true, "The district attorney declined in writing."), (code, date, confirmed, reason));
        Assert.Empty(section.FindAll("[data-testid=nibrs-clearance-form]"));
        Assert.Empty(section.FindAll("[data-testid=nibrs-clearance-error]"));
        Assert.True(_nibrs.Loads > loads);
    }

    [Fact]
    public void A_removal_sends_its_reason_and_reloads_the_section()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.IncidentClear];
        var section = Render(Data("B"));
        var loads = _nibrs.Loads;

        section.FindAll("[data-testid=nibrs-exceptional-clearance] button")
            .Single(b => b.GetAttribute("aria-label") == "Remove the exceptional clearance").Click();
        section.Find("#nibrs-clearance-removal-reason").Change("The case was reopened: a witness came forward.");
        _nibrs.Data = Data();
        section.Find("[data-testid=nibrs-clearance-removal-form] button.btn-danger").Click();

        Assert.Equal("The case was reopened: a witness came forward.", Assert.Single(_nibrs.Removed));
        Assert.True(_nibrs.Loads > loads);
        Assert.Empty(section.FindAll("[data-testid=nibrs-clearance-removal-form]"));
        Assert.Equal(["Clear exceptionally"], ClearanceButtons(section));
    }

    [Fact]
    public void A_form_left_open_on_one_incident_is_not_kept_for_the_next()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.IncidentClear];
        var section = Render(Data());
        section.Find("[data-testid=nibrs-exceptional-clearance] button").Click();
        section.Find("#nibrs-clearance-reason").Change("Typed for the first incident.");

        section.Render(p => p.Add(c => c.IncidentId, Guid.NewGuid()));

        Assert.Empty(section.FindAll("[data-testid=nibrs-clearance-form]"));
        section.Find("[data-testid=nibrs-exceptional-clearance] button").Click();
        Assert.Equal(string.Empty, section.Find("#nibrs-clearance-reason").GetAttribute("value") ?? string.Empty);
    }

    [Fact]
    public void The_texas_panels_show_only_when_the_view_carries_the_texas_addendum()
    {
        _user.Permissions = [Permissions.IncidentRead];
        var other = Render(Data());
        Assert.Empty(other.FindAll("[data-testid=nibrs-family-violence]"));
        Assert.DoesNotContain("Texas Segment 9", other.Markup);

        var texas = Render(Data(texas: Texas()));
        Assert.Single(texas.FindAll("[data-testid=nibrs-family-violence]"));
        Assert.Contains("Sexual assault (Texas Segment 9)", texas.Markup);
    }

    [Fact]
    public void An_arrestee_rows_findings_are_listed_under_it_and_not_again()
    {
        _user.Permissions = [Permissions.IncidentRead];
        var arrestId = Guid.NewGuid();
        var row = new IncidentArresteeDto(1, "01", "N", true, NibrsArrestSourceKind.Arrest, arrestId, "26-1", new DateOnly(2026, 11, 2), "T",
            new NibrsArresteeDetails(), [new NibrsArrestRecordDto(NibrsArrestSourceKind.Arrest, arrestId, "A-1", true, true, 7)]);
        var underRow = new NibrsFinding("601", NibrsFindingSeverity.Error, "Arrestee", arrestId, "Arrestee 01: A-1", "Enter DE 46.");
        var incidentWide = new NibrsFinding("656", NibrsFindingSeverity.Error, "Arrestee", null, "Incident", "Arrestee numbering.");

        var section = Render(Data(arrestees: [row], findings: [underRow, incidentWide]));

        Assert.Contains("Enter DE 46.", section.Find("[data-testid=nibrs-arrestee-finding]").TextContent);
        var general = section.Find("[data-testid=nibrs-findings]").TextContent;
        Assert.DoesNotContain("Enter DE 46.", general);
        Assert.Contains("Arrestee numbering.", general);
    }

    [Fact]
    public void A_refused_family_violence_override_is_said_on_the_section()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.IncidentWrite];
        var section = Render(Data(texas: Texas()), canModify: true);
        _nibrs.Failure = new InvalidOperationException("Incident 2026-0001 is locked by another user.");

        section.Find("#nibrs-family-violence-override").Change("N");

        Assert.Contains("locked by another user", section.Find(".alert-danger").TextContent);
        // The stored value (none) is rendered again; that the browser's select shows it rather than the choice rests on
        // the @key bump, which bUnit's markup cannot tell apart, and was checked in the browser.
        Assert.Equal(string.Empty, section.Find("#nibrs-family-violence-override").GetAttribute("value"));
        Assert.Equal([(bool?)false], _nibrs.FamilyViolence);
    }

    public void Dispose() => _context.Dispose();

    internal sealed class FakeUser : ICurrentUserContext
    {
        public IReadOnlyCollection<string> Permissions { get; set; } = [];
        public bool IsInRole(string roleName) => false;
        public bool IsDemoUser => false;
        public bool HasPermission(string permission) => Permissions.Contains(permission);
    }

    /// <summary>A service the section's children inject but these tests never call.</summary>
    public class Unused : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new NotSupportedException($"{targetMethod?.Name} is not used by these tests.");
    }

    internal sealed class NoReports : INibrsReportService
    {
        public Task RecordAcceptanceAsync(NibrsReportSourceKind sourceKind, Guid sourceId, string expectedFingerprint, DateOnly acceptedOn, string? reference) =>
            throw new NotSupportedException();

        public Task RecordDeletionAsync(NibrsReportSourceKind sourceKind, Guid sourceId, DateOnly deletedOn) => throw new NotSupportedException();
    }

    internal sealed class FakeNibrs : IIncidentNibrsService
    {
        public IncidentNibrsDto Data { get; set; } = null!;
        public int Loads { get; private set; }
        public Exception? Failure { get; set; }
        public List<(string Code, DateOnly Date, bool Confirmed, string Reason)> Cleared { get; } = [];

        public Task<IncidentNibrsDto> GetAsync(Guid incidentId)
        {
            Loads++;
            return Task.FromResult(Data);
        }

        public Task SetExceptionalClearanceAsync(Guid incidentId, string code, DateOnly date, bool conditionsConfirmed, string reason)
        {
            if (Failure is not null)
                return Task.FromException(Failure);
            Cleared.Add((code, date, conditionsConfirmed, reason));
            return Task.CompletedTask;
        }

        public List<string> Removed { get; } = [];

        public Task RemoveExceptionalClearanceAsync(Guid incidentId, string reason)
        {
            Removed.Add(reason);
            return Task.CompletedTask;
        }

        public Task<Guid> SaveOffenseAsync(Guid incidentId, Guid? offenseId, string offenseCode, IncidentOffenseDetails details) => throw new NotSupportedException();
        public Task RemoveOffenseAsync(Guid incidentId, Guid offenseId) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> AddOffensesFromChargesAsync(Guid incidentId) => throw new NotSupportedException();
        /// <summary>The victims saved, with the incident version each save sent.</summary>
        public List<(Guid? VictimId, Guid? ExpectedVersion)> SavedVictims { get; } = [];

        public Task<Guid> SaveVictimAsync(Guid incidentId, Guid? victimId, IncidentVictimDetails details, Guid? openedNameId = null, Guid? expectedVersion = null)
        {
            SavedVictims.Add((victimId, expectedVersion));
            return Task.FromResult(victimId ?? Guid.NewGuid());
        }
        public Task RemoveVictimAsync(Guid incidentId, Guid victimId) => throw new NotSupportedException();
        public Task<Guid> SaveOffenderAsync(Guid incidentId, Guid? offenderId, IncidentOffenderDetails details, Guid? openedNameId = null, Guid? expectedVersion = null) => throw new NotSupportedException();
        public Task<Guid> AddUnknownOffenderAsync(Guid incidentId) => throw new NotSupportedException();
        public Task RemoveOffenderAsync(Guid incidentId, Guid offenderId) => throw new NotSupportedException();
        public Task SetCargoTheftAsync(Guid incidentId, bool? cargoTheft) => throw new NotSupportedException();
        public List<bool?> FamilyViolence { get; } = [];

        public Task SetTexasFamilyViolenceAsync(Guid incidentId, bool? familyViolence)
        {
            FamilyViolence.Add(familyViolence);
            return Failure is not null ? Task.FromException(Failure) : Task.CompletedTask;
        }

        public Task<Guid> AddTexasSexOffenseAsync(Guid incidentId, TexasSexOffenseLine line) => throw new NotSupportedException();
        public Task UpdateTexasSexOffenseAsync(Guid incidentId, Guid lineId, TexasSexOffenseLine line) => throw new NotSupportedException();
        public Task RemoveTexasSexOffenseAsync(Guid incidentId, Guid lineId) => throw new NotSupportedException();

        /// <summary>The property answers sent (roadmap 1.10N PR 6).</summary>
        public List<(Guid OffenseId, string? Loss, IReadOnlyList<string>? NotSeized)> PropertyLosses { get; } = [];

        public Task SetOffensePropertyLossAsync(Guid incidentId, Guid offenseId, string? propertyLoss, IReadOnlyList<string>? drugTypesNotSeized)
        {
            PropertyLosses.Add((offenseId, propertyLoss, drugTypesNotSeized));
            return Failure is not null ? Task.FromException(Failure) : Task.CompletedTask;
        }

        /// <summary>The drug choices sent.</summary>
        public List<IReadOnlyList<string>> DrugPriorities { get; } = [];

        public Task SetDrugPriorityAsync(Guid incidentId, IReadOnlyList<string> drugTypes)
        {
            DrugPriorities.Add(drugTypes);
            return Failure is not null ? Task.FromException(Failure) : Task.CompletedTask;
        }

        public Task SetTexasDrugSeizureAsync(Guid incidentId, TexasDrugSeizure? seizure) => throw new NotSupportedException();
    }

    /// <summary>Only the agency's today is read by the section.</summary>
    internal sealed class FakeClock : IAgencyClock
    {
        public static readonly DateOnly AgencyToday = new(2026, 11, 20);

        public DateTime Today => AgencyToday.ToDateTime(TimeOnly.MinValue);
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
