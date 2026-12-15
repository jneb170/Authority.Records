using FluentValidation;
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
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.Citations.Queries.GetCitationCorrections;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Citations;

/// <summary>
/// A correction to an issued citation, end to end against in-memory SQLite (the owner's decision of 30 November 2026 on
/// the write-flow audit's item 8): it needs a reason while the agency's CitationCorrectionReason setting says so (by
/// default), through the validators of both saves; each save that changes the issued citation is kept in its history
/// with who, when and why; and its audit row carries the reason, readable but with SSN- and phone-shaped runs masked.
/// </summary>
public sealed class CitationCorrectionFlowTests : IDisposable
{
    private static readonly DateTime IssuedAt = DateTime.UtcNow.Date.AddDays(-1).AddHours(14);
    private const string Ssn = "123-45-6789";

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly TestCitationChoices _choices;

    public CitationCorrectionFlowTests()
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
        services.AddSingleton<IUserLookupService>(new JurisdictionNames(_jurisdictionId, _userId, "Ofc. Chen"));
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
        _choices = TestCitationChoices.Seed(db, _jurisdictionId, _agencyId);
    }

    [Fact]
    public async Task ACorrection_IsKeptInTheHistory_WithWhoWhenAndWhy_AndItsAuditRowMasksAnSsn()
    {
        var citationId = await IssuedCitationAsync();
        var typed = $"  Wrong address on the copy; defendant gave {Ssn} by mistake  ";

        await Send(CompleteSave(citationId) with { Description = "Open container, front seat", CorrectionReason = typed });

        var correction = Assert.Single((await Send(new GetCitationCorrectionsQuery(citationId)))!);
        Assert.Equal(typed.Trim(), correction.Reason);
        Assert.Equal(_userId, correction.UserId);
        Assert.Equal("Ofc. Chen", correction.UserName);
        Assert.True(correction.CorrectedAtUtc > DateTime.UtcNow.AddMinutes(-5));

        // The record keeps the reason as typed; its change row keeps it readable with the SSN masked, in the message
        // and the payload, as an amendment's reason.
        var row = Assert.Single(await CorrectionRowsAsync(citationId));
        Assert.Equal("Citation", row.RecordType);
        Assert.Equal(_userId, row.UserId);
        Assert.Equal("Issued citation corrected. Reason: Wrong address on the copy; defendant gave [SSN] by mistake", row.Message);
        Assert.DoesNotContain(Ssn, row.Payload);
        Assert.Contains("[SSN]", row.Payload);
    }

    [Fact]
    public async Task WithoutAReason_ACorrectionIsRefused_ByDefault_AndNothingIsSaved()
    {
        var citationId = await IssuedCitationAsync();

        var refused = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(CompleteSave(citationId) with { Description = "Changed without saying why", CorrectionReason = "   " }));

        var error = Assert.Single(refused.Errors);
        Assert.Equal(nameof(SaveCitationPageCommand.CorrectionReason), error.PropertyName);
        Assert.Equal("Say why you are correcting this issued citation.", error.ErrorMessage);
        Assert.Equal("Open container of alcohol in a vehicle", await DescriptionAsync(citationId));
        Assert.Empty((await Send(new GetCitationCorrectionsQuery(citationId)))!);
        Assert.Empty(await CorrectionRowsAsync(citationId));
    }

    [Fact]
    public async Task TheDetailsOnlyUpdate_NeedsTheReasonToo_AndIsKeptInTheHistory()
    {
        var citationId = await IssuedCitationAsync();
        var update = new UpdateCitationDetailsCommand(citationId, null, "Open container, rear seat", IssuedAt, _choices.CourtId,
            "CT-2026-000006", _choices.LocationId);

        var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(update));
        Assert.Equal(nameof(UpdateCitationDetailsCommand.CorrectionReason), Assert.Single(refused.Errors).PropertyName);

        await Send(update with { CorrectionReason = "Seat misrecorded" });
        Assert.Equal("Seat misrecorded", Assert.Single((await Send(new GetCitationCorrectionsQuery(citationId)))!).Reason);
    }

    [Fact]
    public async Task TheAgencyMayLetACorrectionGoWithoutAReason_AndItIsStillKept()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationCorrectionReason, CitationCorrectionReasonModes.Optional));
        var citationId = await IssuedCitationAsync();

        await Send(CompleteSave(citationId) with { Description = "Open container, front seat" });
        await Send(CompleteSave(citationId) with { Description = "Open container, driver's seat", CorrectionReason = "Seat" });

        var corrections = (await Send(new GetCitationCorrectionsQuery(citationId)))!;
        Assert.Equal(2, corrections.Count);
        // Newest first.
        Assert.Equal("Seat", corrections[0].Reason);
        Assert.Null(corrections[1].Reason);
        Assert.Contains(await CorrectionRowsAsync(citationId),
            r => r.Message == "Issued citation corrected. No reason given (the agency does not require one).");
    }

    [Fact]
    public async Task ASaveThatChangesNothing_AndAnEditBeforeIssue_AreNoCorrection()
    {
        var citationId = await CreateCitationAsync();
        // Not yet issued: edited, not corrected, and no reason is asked for.
        await Send(CompleteSave(citationId));
        await Send(CompleteSave(citationId) with { Description = "Open container, front seat" });
        await Send(new IssueCitationCommand(citationId));

        await Send(CompleteSave(citationId) with { Description = "Open container, front seat", CorrectionReason = "Nothing really" });

        Assert.Empty((await Send(new GetCitationCorrectionsQuery(citationId)))!);
        Assert.Empty(await CorrectionRowsAsync(citationId));
    }

    [Fact]
    public async Task AChangeOnlyToThePlace_OrToWhatIsKeptBesideTheCitation_IsACorrection()
    {
        var citationId = await IssuedCitationAsync();

        // The place alone, then the officer alone (kept in its own table beside the citation).
        await Send(CompleteSave(citationId) with { LocationId = _choices.CourtLocationId, CorrectionReason = "Wrong place" });
        await Send(CompleteSave(citationId) with
        {
            LocationId = _choices.CourtLocationId,
            OfficerProfile = new CitationOfficerProfileInput(null, null, "M. Chen", "Police Officer", "232", "2B21"),
            CorrectionReason = "Badge number",
        });

        Assert.Equal(["Badge number", "Wrong place"], (await Send(new GetCitationCorrectionsQuery(citationId)))!.Select(c => c.Reason));
    }

    [Theory]
    [InlineData("Never")]
    [InlineData("")]
    public async Task TheSetting_TakesOnlyItsModes(string value)
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationCorrectionReason, value)));
    }

    private async Task<Guid> IssuedCitationAsync()
    {
        var citationId = await CreateCitationAsync();
        await Send(CompleteSave(citationId));
        await Send(new IssueCitationCommand(citationId));
        return citationId;
    }

    private SaveCitationPageCommand CompleteSave(Guid citationId) => Versioned(new SaveCitationPageCommand(
        CitationId: citationId,
        DefendantNameId: null,
        Description: "Open container of alcohol in a vehicle",
        IssueDate: IssuedAt,
        CourtId: _choices.CourtId,
        CitationNum: "CT-2026-000006",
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

    private async Task<string> DescriptionAsync(Guid citationId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Citations.Where(c => c.Id == citationId).Select(c => c.Description).SingleAsync();
    }

    private async Task<List<AuditLogReadModel>> CorrectionRowsAsync(Guid citationId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AggregateId == citationId && a.ActionType == "Corrected")
            .OrderBy(a => a.AggregateVersion)
            .ToListAsync();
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

    /// <summary>One user's name, given only for their own jurisdiction, as the real lookup gives names.</summary>
    private sealed class JurisdictionNames(Guid jurisdictionId, Guid userId, string name) : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(id == userId ? name : null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default) =>
            Task.FromResult(ids.Where(id => id == userId).Distinct().ToDictionary(id => id, _ => name));

        public Task<Dictionary<Guid, string>> GetNamesInJurisdictionAsync(IEnumerable<Guid> ids, Guid jurisdiction, CancellationToken cancellationToken = default) =>
            Task.FromResult(jurisdiction == jurisdictionId
                ? ids.Where(id => id == userId).Distinct().ToDictionary(id => id, _ => name)
                : new Dictionary<Guid, string>());
    }
}
