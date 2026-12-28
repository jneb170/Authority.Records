using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles.Commands;

/// <summary>
/// Links a person in the name index to a vehicle as its registered owner, a lienholder, a lessee or a known user, with
/// what the link rests on (roadmap 1.9, D5). Under the vehicle's lock rules, as plates are. Needs
/// <see cref="Permissions.NameRead"/> as well. One current link per person and role. A driver or passenger on one
/// report is that report's fact, not a link on the vehicle. Returns the link's id.
/// </summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record LinkVehiclePersonCommand(
    Guid VehicleId,
    Guid NameId,
    string Role,
    string Basis,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null) : IRequest<Guid>, IRateLimitedCommand;

public sealed class LinkVehiclePersonCommandValidator : AbstractValidator<LinkVehiclePersonCommand>
{
    public LinkVehiclePersonCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.NameId).NotEmpty();
        RuleFor(x => x.Role)
            .Must(r => VehiclePersonRoles.Find(r) is not null)
            .WithMessage($"The role must be one of: {string.Join(", ", VehiclePersonRoles.All)}.");
        RuleFor(x => x.Basis)
            .Must(b => VehiclePersonBases.Find(b) is not null)
            .WithMessage($"Say what the link rests on: {string.Join(", ", VehiclePersonBases.All)}.");
        RuleFor(x => x.ToDate!.Value.Date).GreaterThanOrEqualTo(x => x.FromDate!.Value.Date)
            .When(x => x.FromDate.HasValue && x.ToDate.HasValue)
            .WithMessage("A person link cannot end before it began.");
        VehicleSourceRules.Apply(this, x => x.SourceOwnerType, x => x.SourceOwnerId);
    }
}

/// <summary>Records the day a person stopped holding their role on a vehicle (D5). The history is kept, never rewritten.</summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record EndVehiclePersonLinkCommand(Guid VehicleId, Guid LinkId, DateTime ToDate) : IRequest;

public sealed class EndVehiclePersonLinkCommandValidator : AbstractValidator<EndVehiclePersonLinkCommand>
{
    public EndVehiclePersonLinkCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.LinkId).NotEmpty();
        RuleFor(x => x.ToDate).NotEmpty();
    }
}

/// <summary>Takes a person link entered in error off a vehicle. The row is kept and audited, never deleted (D5).</summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record RemoveVehiclePersonLinkCommand(Guid VehicleId, Guid LinkId) : IRequest;

public sealed class RemoveVehiclePersonLinkCommandValidator : AbstractValidator<RemoveVehiclePersonLinkCommand>
{
    public RemoveVehiclePersonLinkCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.LinkId).NotEmpty();
    }
}

public sealed class VehiclePersonHandlers :
    IRequestHandler<LinkVehiclePersonCommand, Guid>,
    IRequestHandler<EndVehiclePersonLinkCommand>,
    IRequestHandler<RemoveVehiclePersonLinkCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;

    public VehiclePersonHandlers(
        IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, ICurrentUserContext currentUser)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
    }

    public async Task<Guid> Handle(LinkVehiclePersonCommand request, CancellationToken cancellationToken)
    {
        VehicleRules.EnsureCanReadNames(_currentUser);
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);
        await VehicleRules.EnsureNameAsync(_db, request.NameId, cancellationToken);
        var source = VehicleCommandSupport.Source(request.SourceOwnerType, request.SourceOwnerId);
        await VehicleRules.EnsureSourceAsync(_db, source, cancellationToken);

        var agencyId = _tenantProvider.GetAgencyId();
        var link = vehicle.LinkPerson(
            new VehiclePersonLinkDetails
            {
                NameId = request.NameId,
                Role = request.Role,
                Basis = request.Basis,
                FromDate = request.FromDate,
                ToDate = request.ToDate,
                Source = source
            },
            _modificationContext,
            agencyId,
            await VehicleRules.AgencyTodayAsync(_db, agencyId, cancellationToken));
        await _db.SaveChangesAsync(cancellationToken);
        return link.Id;
    }

    public async Task Handle(EndVehiclePersonLinkCommand request, CancellationToken cancellationToken)
    {
        VehicleRules.EnsureCanReadNames(_currentUser);
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);
        var agencyId = _tenantProvider.GetAgencyId();
        await EnsureLinkVisibleAsync(vehicle, request.LinkId, agencyId, cancellationToken);
        vehicle.EndPersonLink(request.LinkId, request.ToDate, _modificationContext,
            await VehicleRules.AgencyTodayAsync(_db, agencyId, cancellationToken));
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(RemoveVehiclePersonLinkCommand request, CancellationToken cancellationToken)
    {
        VehicleRules.EnsureCanReadNames(_currentUser);
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);
        await EnsureLinkVisibleAsync(vehicle, request.LinkId, _tenantProvider.GetAgencyId(), cancellationToken);
        vehicle.RemovePersonLink(request.LinkId, _modificationContext);
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// A removed link is only its recording agency's to see (D20), so only that agency may touch it; one learned from a report closed to the
    /// user (3.3 D18) is not there for them, as on the vehicle's page.
    /// </summary>
    private async Task EnsureLinkVisibleAsync(Vehicle vehicle, Guid linkId, Guid agencyId, CancellationToken cancellationToken)
    {
        var link = vehicle.PersonLinks.FirstOrDefault(l => l.Id == linkId);
        if (link is null || (link.IsRemoved && link.RecordedByAgencyId != agencyId)
            || (await AgencyScopeExtensions.ClosedSourcesAsync(_db.Access, [link.SourceOwnerId], cancellationToken)).Count > 0)
            throw new InvalidOperationException("Person link not found.");
    }
}
