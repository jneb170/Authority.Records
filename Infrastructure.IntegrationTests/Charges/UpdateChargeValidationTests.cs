using FluentValidation;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges.Commands.CreateCharge;
using Modules.Records.Application.Charges.Commands.UpdateCharge;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// UpdateChargeCommand applies the NIBRS rules (current code, matching group, allowed crime-against)
/// only when the update changes one of those values, so an agency row saved before the rules existed
/// can still have its statute, level or citation eligibility edited. Create stays strict.
/// </summary>
public sealed class UpdateChargeValidationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public UpdateChargeValidationTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new TestTenantProvider(_jurisdictionId, _agencyId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(Guid.NewGuid()));
        services.AddScoped<ICurrentUserContext, TestCurrentUser>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddApplication();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task LegacyRow_WithRetiredCodeAndFreeTextGroup_CanHaveItsStatuteLevelAndEligibilityEdited()
    {
        var chargeId = await AddLegacyChargeAsync();

        await Send(Update(chargeId) with
        {
            OffenseLevel = OffenseLevel.ClassBMisdemeanor,
            IsCitationEligible = false,
            StatuteCode = "PC",
            StatuteCitation = "32.41(a)",
        });

        var stored = await LoadAsync(chargeId);
        Assert.Equal("90A", stored.UcrCode);
        Assert.Equal("Bad checks group", stored.NibrsGroup);
        Assert.Equal("32.41(a)", stored.StatuteCitation);
        Assert.False(stored.IsCitationEligible);
    }

    [Fact]
    public async Task ChangingTheCode_AppliesTheNibrsRules_AndNamesTheGroupField()
    {
        var chargeId = await AddLegacyChargeAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Send(Update(chargeId) with { UcrCode = "90Z" }));

        var error = Assert.Single(ex.Errors);
        Assert.Equal(nameof(UpdateChargeCommand.NibrsGroup), error.PropertyName);
        Assert.StartsWith("NIBRS group:", error.ErrorMessage);
        Assert.Contains("Group B", error.ErrorMessage);
    }

    [Fact]
    public async Task ChangingTheGroup_WhileKeepingARetiredCode_NamesTheCodeField()
    {
        var chargeId = await AddLegacyChargeAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Send(Update(chargeId) with { NibrsGroup = "Group B" }));

        var error = Assert.Single(ex.Errors);
        Assert.Equal(nameof(UpdateChargeCommand.UcrCode), error.PropertyName);
        Assert.StartsWith("NIBRS offense code:", error.ErrorMessage);
        Assert.Contains("90A", error.ErrorMessage);
    }

    [Fact]
    public async Task ChangingCrimeAgainst_ToOneTheCodeDoesNotAllow_NamesTheCrimeAgainstField()
    {
        var chargeId = await Send(new CreateChargeCommand("Disorderly Conduct", "Part II", "Group B", "Society", "90C", OffenseLevel.ClassCMisdemeanor, true));

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Send(new UpdateChargeCommand(
            chargeId, "Disorderly Conduct", "Part II", "Group B", "Person", "90C", OffenseLevel.ClassCMisdemeanor, true, true)));

        var error = Assert.Single(ex.Errors);
        Assert.Equal(nameof(UpdateChargeCommand.CrimeAgainst), error.PropertyName);
        Assert.StartsWith("Crime against:", error.ErrorMessage);
    }

    [Fact]
    public async Task ReclassifyingALegacyRow_ToAValidCode_IsAccepted()
    {
        var chargeId = await AddLegacyChargeAsync();

        await Send(Update(chargeId) with { UcrCode = "90Z", NibrsGroup = "Group B", CrimeAgainst = "Property" });

        Assert.Equal("90Z", (await LoadAsync(chargeId)).UcrCode);
    }

    [Fact]
    public async Task Create_StaysStrict_ForARetiredCode()
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(() => Send(
            new CreateChargeCommand("Issuance of Bad Check", "Part II", "Group B", "Property", "90A", OffenseLevel.ClassCMisdemeanor, true)));

        Assert.Contains(ex.Errors, e => e.PropertyName == nameof(CreateChargeCommand.UcrCode));
    }

    [Fact]
    public async Task Update_WithoutChargeId_IsInvalid()
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(() => Send(new UpdateChargeCommand(
            Guid.Empty, "Disorderly Conduct", "Part II", "Group B", "Society", "90C", OffenseLevel.ClassCMisdemeanor, true, true)));

        Assert.Contains(ex.Errors, e => e.PropertyName == nameof(UpdateChargeCommand.ChargeId));
    }

    /// <summary>An agency row saved before the NIBRS rules: retired code 90A and a free-text group.</summary>
    private async Task<Guid> AddLegacyChargeAsync()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var charge = new Charge(_jurisdictionId, _agencyId, UsStates.Texas, "Issuance of Bad Check", "Part II", "Bad checks group", "Property", "90A",
            OffenseLevel.ClassCMisdemeanor, true, "PC", "32.41");
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    private static UpdateChargeCommand Update(Guid chargeId) => new(
        chargeId, "Issuance of Bad Check", "Part II", "Bad checks group", "Property", "90A",
        OffenseLevel.ClassCMisdemeanor, true, true, "PC", "32.41");

    private async Task<Charge> LoadAsync(Guid chargeId)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Charges.AsNoTracking().SingleAsync(c => c.Id == chargeId);
    }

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
}
