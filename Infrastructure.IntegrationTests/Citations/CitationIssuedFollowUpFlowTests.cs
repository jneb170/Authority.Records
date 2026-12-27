using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.IssueCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationChargeStatute;
using Modules.Records.Application.Citations.Queries.GetCitationIssueProblems;
using Modules.Records.Application.Citations.Queries.GetCitationIssueWarnings;
using Modules.Records.Application.Citations.Queries.GetCitationPrintNotices;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Citations;

/// <summary>
/// Follow-ups to issue #124 for citations that were already issued (owner's answers on #196): an
/// appearance under the state's 10-day floor is a warning on the record, not a block, and an issued
/// citation that lacks what a citation must carry stays Issued.
/// </summary>
public sealed class CitationIssuedFollowUpFlowTests : IDisposable
{
    private static readonly DateTime IssuedAt = DateTime.UtcNow.Date.AddDays(-1).AddHours(14);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly TestCitationChoices _choices;

    public CitationIssuedFollowUpFlowTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext, TestCurrentUser>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<IUserLookupService>(_ => new TestUserNames(new Dictionary<Guid, string>()));
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
        _choices = TestCitationChoices.Seed(db, _jurisdictionId, _agencyId);
    }

    // ---- Under-floor warning ----------------------------------------------------------------

    [Fact]
    public async Task IssuedCitation_WithAnAppearanceUnderTheFloor_IsWarned_NotInvalid()
    {
        var citationId = await IssueCompleteAsync();
        await SetAppearanceAsync(citationId, IssuedAt.Date.AddDays(6).AddHours(9)); // issued before the floor existed

        var warning = Assert.Single((await Send(new GetCitationIssueWarningsQuery(citationId)))!);

        Assert.Equal(CitationIssueRequirements.AppearanceUnderStateFloor, warning.Code);
        Assert.Contains("6 days", warning.Message);
        Assert.Empty((await Send(new GetCitationIssueProblemsQuery(citationId)))!);
        Assert.True(await IsIssuedAsync(citationId));
    }

    [Fact]
    public async Task IssuedCitation_AtOrPastTheFloor_HasNoWarning()
    {
        var citationId = await IssueCompleteAsync();

        Assert.Empty((await Send(new GetCitationIssueWarningsQuery(citationId)))!);

        await SetAppearanceAsync(citationId, IssuedAt.Date.AddDays(10).AddHours(9));
        Assert.Empty((await Send(new GetCitationIssueWarningsQuery(citationId)))!);
    }

    [Fact]
    public async Task PendingCitation_GetsNoWarning_BecauseIssuingRefusesTheSameDate()
    {
        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        await Send(save with { OffenseDetails = save.OffenseDetails! with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(6).AddHours(9) } });

        Assert.Empty((await Send(new GetCitationIssueWarningsQuery(citationId)))!);
    }

    [Fact]
    public async Task OutsideTexas_AnIssuedCitationHasNoFloorWarning()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var citationId = await IssueCompleteAsync();
        await SetAppearanceAsync(citationId, IssuedAt.Date.AddDays(3).AddHours(9));

        Assert.Empty((await Send(new GetCitationIssueWarningsQuery(citationId)))!);
    }

    [Fact]
    public async Task Warnings_ForAnotherAgencysCitation_AreNull()
    {
        Assert.Null(await Send(new GetCitationIssueWarningsQuery(Guid.NewGuid())));
    }

    // ---- Needs correction ---------------------------------------------------------------------

    /// <summary>
    /// For every element the law requires, an issued citation that lacks it (as one issued before #124
    /// would) is reported by the citation page's check and listed by the "needs correction" filter: the
    /// filter runs in the database but gives the same answer as <see cref="CitationIssueRequirements.Evaluate"/>.
    /// </summary>
    [Theory]
    [InlineData(CitationIssueRequirements.DefendantName)]
    [InlineData(CitationIssueRequirements.DefendantAddress)]
    [InlineData(CitationIssueRequirements.Offense)]
    [InlineData(CitationIssueRequirements.OffenseDateTime)]
    [InlineData(CitationIssueRequirements.OffenseLocation)]
    [InlineData(CitationIssueRequirements.Officer)]
    [InlineData(CitationIssueRequirements.Court)]
    [InlineData(CitationIssueRequirements.CourtAddress)]
    [InlineData(CitationIssueRequirements.AppearanceDateTime)]
    [InlineData(CitationIssueRequirements.AppearanceTooSoon)]
    public async Task NeedsCorrection_ListsAnIssuedCitationMissingAnyLegalElement(string code)
    {
        var broken = await IssueCompleteAsync();
        var complete = await IssueCompleteAsync();
        await RemoveAsync(broken, code);

        var problems = (await Send(new GetCitationIssueProblemsQuery(broken)))!.Select(p => p.Code).ToList();
        var listed = await NeedsCorrectionIdsAsync();

        Assert.Contains(code, problems);
        Assert.Equal([broken], listed);
        Assert.Empty((await Send(new GetCitationIssueProblemsQuery(complete)))!);
        Assert.True(await IsIssuedAsync(broken)); // it stays Issued (#196)
    }

    [Fact]
    public async Task NeedsCorrection_ListsAnIssuedCitationWhoseOffenseTimeIsUnknown_AndItsDtoSaysSo()
    {
        // The date and time of the offense is a legal element, so a date alone does not meet it: the issue check, the
        // list's database filter and the citation's own mark agree.
        var dateOnly = await IssueCompleteAsync();
        var complete = await IssueCompleteAsync();
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Citations.IgnoreQueryFilters().Where(c => c.Id == dateOnly)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.IssuedAtTimeUnknown, true));
        }

        Assert.Contains(CitationIssueRequirements.OffenseDateTime,
            (await Send(new GetCitationIssueProblemsQuery(dateOnly)))!.Select(p => p.Code));
        Assert.Equal([dateOnly], await NeedsCorrectionIdsAsync());
        Assert.True((await Send(new GetCitationByIdQuery(dateOnly)))!.NeedsCorrection);
        Assert.False((await Send(new GetCitationByIdQuery(complete)))!.NeedsCorrection);
        Assert.True(await IsIssuedAsync(dateOnly));
    }

    [Fact]
    public async Task NeedsCorrection_LeavesOutPendingCitations_AndAgencyOnlyRequirements()
    {
        // Pending and incomplete: it belongs to the issue checklist, not the correction queue.
        await CreateCitationAsync();

        // Issued, then the agency tightened its settings: not a legal defect, so not listed.
        var issued = await IssueCompleteAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationIssueRequiredFields, "ViolationStatute,OfficerIdentifier,VehiclePlate"));

        Assert.Empty(await NeedsCorrectionIdsAsync());
        Assert.Empty((await Send(new GetCitationIssueProblemsQuery(issued)))!);
    }

    [Fact]
    public async Task NeedsCorrection_CombinesWithTheOtherFilters()
    {
        var broken = await IssueCompleteAsync();
        await RemoveAsync(broken, CitationIssueRequirements.Court);
        await IssueCompleteAsync();

        var page = await Send(new GetCitationsPageQuery(DescriptionContains: "open container", NeedsCorrection: true));
        Assert.Equal(broken, Assert.Single(page.Items).Id);
        Assert.Equal(1, page.TotalCount);

        var none = await Send(new GetCitationsPageQuery(DescriptionContains: "speeding", NeedsCorrection: true));
        Assert.Empty(none.Items);
    }

    // ---- Statute from the linked charge -------------------------------------------------------

    [Fact]
    public async Task BlankSection_TheLinkedDpsChargesStatute_MeetsTheStatuteElement()
    {
        var citationId = await CreateWithoutOwnStatuteAsync(ownSourceTicked: false);
        Assert.Contains(CitationIssueRequirements.ViolationStatute, await ProblemCodesAsync(citationId));

        var charge = await AddChargeAsync(Charge.FromDpsList(_jurisdictionId, _agencyId, "53990011", "DISORDERLY CONDUCT - LANGUAGE",
            "PC", "42.01(a)(1)", OffenseLevel.ClassCMisdemeanor, 20, new DateOnly(2025, 9, 1)));
        await LinkAsync(citationId, charge);

        Assert.Empty(await ProblemCodesAsync(citationId));
        Assert.Equal(new CitationChargeStatuteDto("PC 42.01(a)(1)", IsStateStatute: true), await Send(new GetCitationChargeStatuteQuery(citationId)));

        await Send(new IssueCitationCommand(citationId));
        Assert.True(await IsIssuedAsync(citationId));
    }

    [Fact]
    public async Task AgencyDefinedCharge_WithAStatuteCodeTheDpsListUses_IsAStateStatute()
    {
        await AddChargeAsync(Charge.FromDpsList(_jurisdictionId, _agencyId, "54040006", "DRIVING WHILE LICENSE INVALID",
            "TRC", "521.457", OffenseLevel.ClassBMisdemeanor, 20, new DateOnly(2025, 9, 1)));
        var speeding = await AddChargeAsync(AgencyCharge("Speeding", "trc", "545.351"));
        var citationId = await CreateWithoutOwnStatuteAsync(ownSourceTicked: false);
        await LinkAsync(citationId, speeding);

        Assert.Equal(new CitationChargeStatuteDto("TRC 545.351", IsStateStatute: true), await Send(new GetCitationChargeStatuteQuery(citationId)));
        Assert.Empty(await ProblemCodesAsync(citationId));
    }

    [Fact]
    public async Task ChargeThatDoesNotSayWhichBox_CountsOnlyWhenTheOfficerTickedOne()
    {
        var ordinance = await AddChargeAsync(AgencyCharge("Noise after 10 PM", "CO", "12-34"));

        var unticked = await CreateWithoutOwnStatuteAsync(ownSourceTicked: false);
        await LinkAsync(unticked, ordinance);
        Assert.Equal(new CitationChargeStatuteDto("CO 12-34", IsStateStatute: false), await Send(new GetCitationChargeStatuteQuery(unticked)));
        Assert.Contains(CitationIssueRequirements.ViolationStatute, await ProblemCodesAsync(unticked));

        var ticked = await CreateWithoutOwnStatuteAsync(ownSourceTicked: true);
        await LinkAsync(ticked, ordinance);
        Assert.Empty(await ProblemCodesAsync(ticked));
    }

    [Fact]
    public async Task GenericClassCRow_GivesNoSection()
    {
        var generic = await AddChargeAsync(Charge.FromDpsList(_jurisdictionId, _agencyId, "23999999", "THEFT CLASS C",
            "X", "CLASS C", OffenseLevel.ClassCMisdemeanor, 20, new DateOnly(2025, 9, 1)));
        var citationId = await CreateWithoutOwnStatuteAsync(ownSourceTicked: true);
        await LinkAsync(citationId, generic);

        Assert.Null(await Send(new GetCitationChargeStatuteQuery(citationId)));
        Assert.Contains(CitationIssueRequirements.ViolationStatute, await ProblemCodesAsync(citationId));
    }

    [Fact]
    public async Task OwnSectionWithoutABox_IsNotCompletedByTheCharge()
    {
        var charge = await AddChargeAsync(Charge.FromDpsList(_jurisdictionId, _agencyId, "53990011", "DISORDERLY CONDUCT - LANGUAGE",
            "PC", "42.01(a)(1)", OffenseLevel.ClassCMisdemeanor, 20, new DateOnly(2025, 9, 1)));
        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        await Send(save with { OffenseDetails = save.OffenseDetails! with { ViolationSourceTypeId = null } });
        await LinkAsync(citationId, charge);

        // The form prints the officer's section, so the charge's box does not complete it.
        Assert.Contains(CitationIssueRequirements.ViolationStatute, await ProblemCodesAsync(citationId));
    }

    // ---- Notices printed on the citation ------------------------------------------------------

    [Fact]
    public async Task PrintNotices_InTexas_UseTheStateDefault_OrTheAgencysWording()
    {
        var notices = await Send(new GetCitationPrintNoticesQuery());
        Assert.Equal(StateProfile.TexasCitationFineAlternativesNotice, notices.FineAlternatives);
        Assert.Equal(StateProfile.TexasCitationFirearmAdmonishment, notices.FirearmAdmonishment);
        // Transportation Code 543.202(a): the RACE box prints the combined list's category.
        Assert.True(notices.RaceOrEthnicityCategory);
        // CCP art. 2B.0053(b)(4): nothing printed until the agency sets its contacts.
        Assert.Equal((null, null, null), (notices.ComplaintPhone, notices.ComplaintMailingAddress, notices.ComplaintEmail));

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationFineAlternativesNotice, "Ask the municipal court clerk about payment plans and community service."));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationComplaintPhone, " 972-555-0100 "));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationComplaintEmail, "complaints@example.org"));
        notices = await Send(new GetCitationPrintNoticesQuery());
        Assert.Equal("Ask the municipal court clerk about payment plans and community service.", notices.FineAlternatives);
        Assert.Equal(StateProfile.TexasCitationFirearmAdmonishment, notices.FirearmAdmonishment);
        Assert.Equal(("972-555-0100", null, "complaints@example.org"), (notices.ComplaintPhone, notices.ComplaintMailingAddress, notices.ComplaintEmail));
    }

    [Fact]
    public async Task PrintNotices_OutsideTexas_AreNone()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationFineAlternativesNotice, "Ask the clerk."));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationComplaintPhone, "972-555-0100"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));

        // No Texas notice, no combined race list and no complaint contact, even one stored while the agency was in Texas.
        var notices = await Send(new GetCitationPrintNoticesQuery());
        Assert.False(notices.RaceOrEthnicityCategory);
        Assert.Equal(CitationPrintNoticesDto.None, notices);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task FineAlternativesNotice_CannotBeBlanked(string value)
    {
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationFineAlternativesNotice, value)));
    }

    [Fact]
    public async Task FineAlternativesNotice_IsCappedAtWhatTheValueColumnHolds()
    {
        // AgencyConfiguration.Value is HasMaxLength(500); PostgreSQL refuses a longer value on save.
        var longest = new string('n', ConfigurationKeys.MaxValueLength);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationFineAlternativesNotice, "  " + longest + "  "));
        Assert.Equal(longest, (await Send(new GetCitationPrintNoticesQuery())).FineAlternatives);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationFineAlternativesNotice, longest + "n")));
    }

    [Fact]
    public async Task EverySetting_IsCappedAtWhatTheValueColumnHolds()
    {
        // The cap is measured on the stored form, and a valid list is stored de-duplicated (roadmap 1.26), so the
        // value has to stay long once stored: distinct tokens, which are not codes and so are kept as entered.
        var tooLong = string.Join(",", Enumerable.Range(0, 100).Select(i => IncidentReportRequirements.Location + i));
        Assert.True(tooLong.Length > ConfigurationKeys.MaxValueLength);

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.IncidentRequiredFields, tooLong)));
        Assert.Contains(error.Errors, e => e.ErrorMessage.Contains($"at most {ConfigurationKeys.MaxValueLength} characters"));
    }

    // ---- Helpers ------------------------------------------------------------------------------

    /// <summary>A number of its own for each citation, the same at every save, past those the agency's sequence gives here.</summary>
    private string NumberOf(Guid citationId)
    {
        if (!_numbered.Contains(citationId))
            _numbered.Add(citationId);
        return $"CT-2026-{101 + _numbered.IndexOf(citationId):000000}";
    }

    private readonly List<Guid> _numbered = [];

    private SaveCitationPageCommand CompleteSave(Guid citationId) => Versioned(new SaveCitationPageCommand(
        CitationId: citationId,
        DefendantNameId: null,
        Description: "Open container of alcohol in a vehicle",
        IssueDate: IssuedAt,
        CourtId: _choices.CourtId,
        CitationNum: NumberOf(citationId),
        LocationId: _choices.LocationId,
        AtTimeOfName: new NameSnapshotInput(
            NameTypes.Person, "Doyle", "Kevin",
            PrimaryAddress: new NameSnapshotAddressDto(null, null, "930 E 15th St #118, Plano, TX 75074")),
        OfficerProfile: new CitationOfficerProfileInput(null, null, "M. Chen", "Police Officer", "231", "2B21"),
        OffenseDetails: new CitationOffenseDetailsInput(
            ViolationSourceTypeId: _choices.ViolationSourceTypeId,
            ViolationSection: "PC 49.031",
            CourtAppearanceDateTime: IssuedAt.Date.AddDays(21).AddHours(9),
            CourtAppearanceLocationId: _choices.CourtLocationId)));

    private async Task<Guid> IssueCompleteAsync()
    {
        var citationId = await CreateCitationAsync();
        await Send(CompleteSave(citationId));
        await Send(new IssueCitationCommand(citationId));
        return citationId;
    }

    private async Task<Guid> CreateWithoutOwnStatuteAsync(bool ownSourceTicked)
    {
        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        await Send(save with
        {
            OffenseDetails = save.OffenseDetails! with
            {
                ViolationSourceTypeId = ownSourceTicked ? _choices.ViolationSourceTypeId : null,
                ViolationSection = null,
            },
        });
        return citationId;
    }

    private Charge AgencyCharge(string name, string statuteCode, string section) =>
        new(_jurisdictionId, _agencyId, "TX", name, "", "", "", "", OffenseLevel.ClassCMisdemeanor, true, statuteCode, section);

    private async Task<Guid> AddChargeAsync(Charge charge)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    private async Task LinkAsync(Guid citationId, Guid chargeId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.CitationChargeLinks.Add(new CitationChargeLink(_jurisdictionId, citationId, chargeId, _userId));
        await db.SaveChangesAsync();
    }

    private async Task<List<string>> ProblemCodesAsync(Guid citationId)
        => (await Send(new GetCitationIssueProblemsQuery(citationId)))!.Select(p => p.Code).ToList();

    private async Task<List<Guid>> NeedsCorrectionIdsAsync()
    {
        var page = await Send(new GetCitationsPageQuery(NeedsCorrection: true, PageSize: 100));
        return page.Items.Select(c => c.Id).ToList();
    }

    /// <summary>Takes one legal element off an issued citation, as a citation issued before #124 might lack it.</summary>
    private async Task RemoveAsync(Guid citationId, string code)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var citations = db.Citations.IgnoreQueryFilters().Where(c => c.Id == citationId);
        var snapshots = db.CitationNameSnapshots.IgnoreQueryFilters().Where(s => s.CitationId == citationId);
        var offense = db.CitationOffenseDetails.IgnoreQueryFilters().Where(o => o.CitationId == citationId);
        var officer = db.CitationOfficerProfiles.IgnoreQueryFilters().Where(o => o.CitationId == citationId);

        switch (code)
        {
            case CitationIssueRequirements.DefendantName:
                await snapshots.ExecuteUpdateAsync(u => u.SetProperty(s => s.LastOrBusinessName, "  "));
                break;
            case CitationIssueRequirements.DefendantAddress:
                await snapshots.ExecuteUpdateAsync(u => u.SetProperty(s => s.PrimaryLocationAddress, (string?)null));
                break;
            case CitationIssueRequirements.Offense:
                await citations.ExecuteUpdateAsync(u => u.SetProperty(c => c.Description, ""));
                break;
            case CitationIssueRequirements.OffenseDateTime:
                await citations.ExecuteUpdateAsync(u => u.SetProperty(c => c.IssueDate, default(DateTime)));
                break;
            case CitationIssueRequirements.OffenseLocation:
                await citations.ExecuteUpdateAsync(u => u.SetProperty(c => c.LocationId, (Guid?)null));
                break;
            case CitationIssueRequirements.Officer:
                await officer.ExecuteUpdateAsync(u => u.SetProperty(o => o.OfficerName, ""));
                break;
            case CitationIssueRequirements.Court:
                await citations.ExecuteUpdateAsync(u => u.SetProperty(c => c.CourtId, (Guid?)null));
                break;
            case CitationIssueRequirements.CourtAddress:
                await offense.ExecuteUpdateAsync(u => u.SetProperty(o => o.CourtAppearanceLocationId, (Guid?)null));
                break;
            case CitationIssueRequirements.AppearanceDateTime:
                await offense.ExecuteUpdateAsync(u => u.SetProperty(o => o.CourtAppearanceDateTime, (DateTime?)null));
                break;
            case CitationIssueRequirements.AppearanceTooSoon:
                await offense.ExecuteUpdateAsync(u => u.SetProperty(o => o.CourtAppearanceDateTime, (DateTime?)IssuedAt.AddHours(-1)));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(code), code, null);
        }
    }

    private async Task SetAppearanceAsync(Guid citationId, DateTime appearance)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.CitationOffenseDetails.IgnoreQueryFilters().Where(o => o.CitationId == citationId)
            .ExecuteUpdateAsync(u => u.SetProperty(o => o.CourtAppearanceDateTime, (DateTime?)appearance));
    }

    private async Task<Guid> CreateCitationAsync()
    {
        var recordNumber = await Send(new CreateCitationCommand("Open container of alcohol in a vehicle", IssuedAt, []));
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = await db.Citations.Where(c => c.RecordNumber == recordNumber).Select(c => c.Id).SingleAsync();

        // Issuing, and correcting an issued citation, need its lock, as on the page (1.25 slice C).
        await Send(new AcquireCitationLockCommand(id));
        return id;
    }

    private async Task<bool> IsIssuedAsync(Guid citationId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Citations.Where(c => c.Id == citationId).Select(c => c.IsIssued).SingleAsync();
    }

    /// <summary>The save at its record's present version (<see cref="TestRecordVersions"/>).</summary>
    private T Versioned<T>(T command) where T : class => TestRecordVersions.Current(_provider, command);

    private async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task Send(IRequest request)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
