using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>The agency's operators of the state system (roadmap 1G.1, D7), those in force first; with <paramref name="IncludeEnded"/>, the ended ones too.</summary>
[RequiresPermission(Permissions.LookupOperators)]
[Audited(AuditKind.Admin)]
public sealed record GetLookupOperatorsQuery(bool IncludeEnded = false) : IRequest<IReadOnlyList<LookupOperatorDto>>;

/// <summary>One operator record's history, newest first.</summary>
[RequiresPermission(Permissions.LookupOperators)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.LookupOperator, SubjectKey = nameof(OperatorId))]
public sealed record GetLookupOperatorHistoryQuery(Guid OperatorId) : IRequest<IReadOnlyList<LookupOperatorChangeDto>>;

/// <summary>Records a person of the agency as an operator, never oneself. Returns the record's id.</summary>
[RequiresPermission(Permissions.LookupOperators)]
[Audited(AuditKind.Admin)]
public sealed record RecordLookupOperatorCommand(Guid UserId, LookupOperatorInput Operator) : IRequest<Guid>
{
    public override string ToString() => $"RecordLookupOperatorCommand for {UserId}";
}

/// <summary>Changes an operator record, never one's own. <paramref name="ExpectedVersion"/> is the version the editor loaded; returns the new one.</summary>
[RequiresPermission(Permissions.LookupOperators)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.LookupOperator, SubjectKey = nameof(OperatorId))]
public sealed record ChangeLookupOperatorCommand(Guid OperatorId, LookupOperatorInput Operator, long ExpectedVersion) : IRequest<long>
{
    public override string ToString() => $"ChangeLookupOperatorCommand {OperatorId}";
}

/// <summary>Ends an operator record: the person can run nothing from now on, and any answers they hold go.</summary>
[RequiresPermission(Permissions.LookupOperators)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.LookupOperator, SubjectKey = nameof(OperatorId))]
public sealed record EndLookupOperatorCommand(Guid OperatorId, long ExpectedVersion) : IRequest;

/// <param name="StateUserId">The user ID the state issued. Left out of the audit row; the record's own history has it.</param>
/// <param name="CertificationEndsOn">The day the certification runs out, from the state's record: nothing is computed for it.</param>
/// <param name="TrainingCompletedOn">The day the security awareness training was last completed.</param>
public sealed record LookupOperatorInput(
    [property: AuditRedact(AuditMask.Omit)] string? StateUserId, LookupAccessLevel? AccessLevel, bool CriminalHistory, DateOnly? CertificationEndsOn, DateOnly? TrainingCompletedOn)
{
    /// <summary>Never the state's ID, wherever this lands.</summary>
    public override string ToString() => "(an operator's record)";
}

/// <param name="Name">The person's name; "A former user" for one who has no account here any more.</param>
/// <param name="TrainingCoversThrough">A year after the training: the last day it covers.</param>
/// <param name="Refusal">Why they could run no lookup today; None when they can.</param>
/// <param name="RunsOutSoon">A date runs out within the agency's days of warning (<c>LookupExpiryWarningDays</c>).</param>
public sealed record LookupOperatorDto(
    Guid Id, Guid UserId, string Name, string StateUserId, LookupAccessLevel AccessLevel, string AccessLevelLabel, bool CriminalHistory, DateOnly CertificationEndsOn,
    DateOnly TrainingCompletedOn, DateOnly TrainingCoversThrough, DateTime? EndedAtUtc, LookupRefusal Refusal, bool RunsOutSoon, long Version)
{
    public override string ToString() => $"(operator record {Id})";
}

public sealed record LookupOperatorChangeDto(DateTime ChangedAtUtc, Guid ChangedByUserId, string ChangedBy, string Summary);

public sealed class LookupOperatorInputValidator : AbstractValidator<LookupOperatorInput>
{
    public LookupOperatorInputValidator()
    {
        RuleFor(o => o.StateUserId).Must(v => LookupOperator.NormalizedStateUserId(v) is not null)
            .WithMessage($"Enter the user ID the state issued: 1 to {LookupOperator.StateUserIdMaxLength} letters, digits, periods, hyphens and underscores.");
        RuleFor(o => o.AccessLevel).NotNull().IsInEnum().WithMessage("Choose the access level the state gave.");
        RuleFor(o => o.CertificationEndsOn).NotNull().WithMessage("Enter the date the certification runs out.");
        RuleFor(o => o.TrainingCompletedOn).NotNull().WithMessage("Enter the date the security awareness training was completed.");
    }
}

public sealed class RecordLookupOperatorValidator : AbstractValidator<RecordLookupOperatorCommand>
{
    public RecordLookupOperatorValidator()
    {
        RuleFor(c => c.UserId).NotEmpty().WithMessage("Choose the person.");
        RuleFor(c => c.Operator).NotNull().SetValidator(new LookupOperatorInputValidator());
    }
}

public sealed class ChangeLookupOperatorValidator : AbstractValidator<ChangeLookupOperatorCommand>
{
    public ChangeLookupOperatorValidator()
    {
        RuleFor(c => c.OperatorId).NotEmpty();
        RuleFor(c => c.Operator).NotNull().SetValidator(new LookupOperatorInputValidator());
    }
}

internal static class LookupOperatorRules
{
    public const string NotFound = "Operator record not found.";

    public static LookupOperatorDetails Details(LookupOperatorInput input) => new(
        input.StateUserId!, input.AccessLevel!.Value, input.CriminalHistory, input.CertificationEndsOn!.Value, input.TrainingCompletedOn!.Value);

    public static async Task<LookupOperator> FindAtVersionAsync(IApplicationDbContext db, Guid agencyId, Guid id, long expectedVersion, CancellationToken cancellationToken)
    {
        var found = await db.LookupOperators.FirstOrDefaultAsync(o => o.Id == id && o.AgencyId == agencyId, cancellationToken) ?? throw new InvalidOperationException(NotFound);
        return found.Version == expectedVersion ? found : throw new RecordVersionConflictException("operator record");
    }

    /// <summary>One record in force for a state-issued ID, so two people never ask under one (D7). Two at once are held by the database.</summary>
    public static async Task EnsureIdIsFreeAsync(IApplicationDbContext db, Guid agencyId, string? stateUserId, Guid? but, CancellationToken cancellationToken)
    {
        var id = LookupOperator.NormalizedStateUserId(stateUserId);
        if (await db.LookupOperators.AnyAsync(o => o.AgencyId == agencyId && o.StateUserId == id && o.EndedAtUtc == null && o.Id != but, cancellationToken))
            throw new DomainException("lookup.operator.id-taken", "Another operator of the agency has this state-issued ID. Two people never run lookups under one ID.");
    }
}

public sealed class GetLookupOperatorsHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, TimeProvider clock)
    : IRequestHandler<GetLookupOperatorsQuery, IReadOnlyList<LookupOperatorDto>>
{
    public async Task<IReadOnlyList<LookupOperatorDto>> Handle(GetLookupOperatorsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var today = InterfaceConnectionRules.AgencyToday(settings, clock);
        var warnFrom = today.AddDays(settings.EffectiveInt(ConfigurationKeys.LookupExpiryWarningDays));
        var operators = await db.LookupOperators.AsNoTracking()
            .Where(o => o.AgencyId == agencyId && (request.IncludeEnded || o.EndedAtUtc == null)).ToListAsync(cancellationToken);
        var names = await users.GetNamesInJurisdictionAsync(operators.Select(o => o.UserId).Distinct(), tenant.GetJurisdictionId(), cancellationToken);
        return operators
            .Select(o => new LookupOperatorDto(o.Id, o.UserId, names.GetValueOrDefault(o.UserId) ?? "A former user", o.StateUserId, o.AccessLevel,
                LookupLabels.Of(o.AccessLevel), o.CriminalHistory, o.CertificationEndsOn, o.TrainingCompletedOn, o.TrainingCoversThrough, o.EndedAtUtc, o.RefusalOn(today),
                RunsOutSoon: o.RefusalOn(today) == LookupRefusal.None && (o.CertificationEndsOn < warnFrom || o.TrainingCoversThrough < warnFrom), o.Version))
            .OrderBy(o => o.EndedAtUtc is not null).ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Id)
            .ToList();
    }
}

public sealed class GetLookupOperatorHistoryHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users)
    : IRequestHandler<GetLookupOperatorHistoryQuery, IReadOnlyList<LookupOperatorChangeDto>>
{
    public async Task<IReadOnlyList<LookupOperatorChangeDto>> Handle(GetLookupOperatorHistoryQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        if (!await db.LookupOperators.AnyAsync(o => o.Id == request.OperatorId && o.AgencyId == agencyId, cancellationToken))
            throw new InvalidOperationException(LookupOperatorRules.NotFound);
        var changes = await db.LookupOperatorChanges.AsNoTracking().Where(c => c.OperatorId == request.OperatorId && c.AgencyId == agencyId)
            .OrderByDescending(c => c.ChangedAtUtc).ThenByDescending(c => c.Id).ToListAsync(cancellationToken);
        var names = await users.GetNamesInJurisdictionAsync(changes.Select(c => c.ChangedByUserId).Distinct(), tenant.GetJurisdictionId(), cancellationToken);
        return changes.Select(c => new LookupOperatorChangeDto(c.ChangedAtUtc, c.ChangedByUserId, names.GetValueOrDefault(c.ChangedByUserId) ?? "A former user", c.Summary)).ToList();
    }
}

public sealed class RecordLookupOperatorHandler(IApplicationDbContext db, ITenantProvider tenant, IUserRoleStore accounts, TimeProvider clock)
    : IRequestHandler<RecordLookupOperatorCommand, Guid>
{
    public async Task<Guid> Handle(RecordLookupOperatorCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        if (!(await accounts.GetAgencyAccountsAsync(agencyId, cancellationToken)).Any(a => a.UserId == request.UserId && a.IsActive))
            throw new DomainException("lookup.operator.user", "Choose somebody of this agency with an active account.");
        if (await db.LookupOperators.AnyAsync(o => o.AgencyId == agencyId && o.UserId == request.UserId && o.EndedAtUtc == null, cancellationToken))
            throw new DomainException("lookup.operator.exists", "This person is recorded as an operator already. Change that record.");
        await LookupOperatorRules.EnsureIdIsFreeAsync(db, agencyId, request.Operator.StateUserId, but: null, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var record = LookupOperator.Record(tenant.GetJurisdictionId(), agencyId, request.UserId, LookupOperatorRules.Details(request.Operator),
            InterfaceConnectionRules.AgencyToday(settings, clock), tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        db.LookupOperators.Add(record);
        await db.SaveChangesAsync(cancellationToken);
        return record.Id;
    }
}

public sealed class ChangeLookupOperatorHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock) : IRequestHandler<ChangeLookupOperatorCommand, long>
{
    public async Task<long> Handle(ChangeLookupOperatorCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var record = await LookupOperatorRules.FindAtVersionAsync(db, agencyId, request.OperatorId, request.ExpectedVersion, cancellationToken);
        await LookupOperatorRules.EnsureIdIsFreeAsync(db, agencyId, request.Operator.StateUserId, but: record.Id, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        record.Change(LookupOperatorRules.Details(request.Operator), InterfaceConnectionRules.AgencyToday(settings, clock), tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return record.Version;
    }
}

public sealed class EndLookupOperatorHandler(IApplicationDbContext db, ITenantProvider tenant, LookupHold hold, TimeProvider clock) : IRequestHandler<EndLookupOperatorCommand>
{
    public async Task Handle(EndLookupOperatorCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var record = await LookupOperatorRules.FindAtVersionAsync(db, agencyId, request.OperatorId, request.ExpectedVersion, cancellationToken);
        record.End(tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        hold.DropPerson(record.UserId, agencyId);
    }
}
