using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>
/// Records the pseudonym a victim chose for a person on an incident (roadmap 1.19, D13; Texas: CCP ch. 58). The person
/// must be on an incident the caller can read, in any role but an offender's. Every release copy and internal print
/// then shows the pseudonym instead of the name. The pseudonym itself is public by design, so it is not redacted.
/// </summary>
[RequiresPermission(Permissions.RecordsPseudonym)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Involvement, SubjectKey = nameof(InvolvementId))]
public sealed record RecordVictimPseudonymCommand(
    Guid InvolvementId, string Pseudonym, string Basis, string? BasisCitation, DateOnly FormReceivedOn) : IRequest<Guid>, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Involvement(InvolvementId)];
}

/// <summary>Withdraws a pseudonym recorded in error.</summary>
[RequiresPermission(Permissions.RecordsPseudonym)]
[Audited(AuditKind.Change, Subject = AuditSubjects.VictimPseudonym, SubjectKey = nameof(Id))]
public sealed record WithdrawVictimPseudonymCommand(Guid Id, Guid? ExpectedVersion, [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Pseudonym(Id)];
}

/// <summary>Records that a duty the pseudonym brings was done (notifying the prosecutor, sending or giving a copy of the form).</summary>
[RequiresPermission(Permissions.RecordsPseudonym)]
[Audited(AuditKind.Change, Subject = AuditSubjects.VictimPseudonym, SubjectKey = nameof(Id))]
public sealed record RecordPseudonymDutyCommand(
    Guid Id, Guid? ExpectedVersion, string Duty, DateOnly OnDate, [property: AuditRedact(AuditMask.Omit)] string? Note) : IRequest, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Pseudonym(Id)];
}

/// <summary>The pseudonyms in force on an incident's persons, with their outstanding duties.</summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetIncidentPseudonymsQuery(Guid IncidentId) : IRequest<IReadOnlyList<VictimPseudonymDto>>;

public sealed record VictimPseudonymDutyDto(string Duty, string Label, DateOnly OnDate, string? Note);

public sealed record VictimPseudonymDto(
    Guid Id,
    Guid InvolvementId,
    string Pseudonym,
    string Basis,
    string BasisLabel,
    string? BasisCitation,
    DateOnly FormReceivedOn,
    IReadOnlyList<VictimPseudonymDutyDto> DutiesDone,
    IReadOnlyList<string> OutstandingDuties,
    string Version);

public sealed class RecordVictimPseudonymValidator : AbstractValidator<RecordVictimPseudonymCommand>
{
    public RecordVictimPseudonymValidator()
    {
        RuleFor(x => x.InvolvementId).NotEmpty();
        RuleFor(x => x.Pseudonym).NotEmpty().MaximumLength(VictimPseudonyms.PseudonymMaxLength);
        RuleFor(x => x.Basis).NotEmpty();
        RuleFor(x => x.BasisCitation).MaximumLength(VictimPseudonyms.CitationMaxLength);
        RuleFor(x => x.FormReceivedOn).GreaterThan(new DateOnly(2000, 1, 1));
    }
}

public sealed class WithdrawVictimPseudonymValidator : AbstractValidator<WithdrawVictimPseudonymCommand>
{
    public WithdrawVictimPseudonymValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(VictimPseudonyms.ReasonMaxLength);
    }
}

public sealed class RecordPseudonymDutyValidator : AbstractValidator<RecordPseudonymDutyCommand>
{
    public RecordPseudonymDutyValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Duty).Must(d => VictimPseudonyms.Duties.Contains(d))
            .WithMessage($"Use one of: {string.Join(", ", VictimPseudonyms.Duties)}.");
        RuleFor(x => x.Note).MaximumLength(VictimPseudonyms.ReasonMaxLength);
    }
}

public sealed class GetIncidentPseudonymsValidator : AbstractValidator<GetIncidentPseudonymsQuery>
{
    public GetIncidentPseudonymsValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

internal static class PseudonymRules
{
    public const string NotFound = "Pseudonym not found.";

    /// <summary>
    /// People on a report are <c>records.read</c> data, and every pseudonym is on an incident: a write that touches them
    /// needs both read permissions, whatever an agency did to its roles.
    /// </summary>
    public static void RequireReads(ICurrentUserContext currentUser)
    {
        if (!currentUser.HasPermission(Permissions.RecordsRead) || !currentUser.HasPermission(Permissions.IncidentRead))
            throw new UnauthorizedAccessException("Recording a pseudonym needs permission to read incidents and the people on them.");
    }

    /// <summary>A pseudonym on an incident the caller can read, tracked for a change; otherwise not found.</summary>
    public static async Task<VictimPseudonym> FindAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var visibleIncidents = db.Incidents.WhereVisibleTo(access).Select(i => i.Id);
        return await db.VictimPseudonyms.WhereVisibleTo(access)
                   .Where(p => visibleIncidents.Contains(p.OwnerId))
                   .FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
               ?? throw new InvalidOperationException(NotFound);
    }
}

public sealed class RecordVictimPseudonymHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser)
    : IRequestHandler<RecordVictimPseudonymCommand, Guid>
{
    private const string AlreadyRecorded = "This person already has a pseudonym. Withdraw it first to record another.";

    /// <summary>Why a pseudonym is refused on an organization on the report (roadmap 1.13, D17).</summary>
    public const string OrganizationRefused = "A pseudonym is recorded for a person. An organization on the report has none.";

    public async Task<Guid> Handle(RecordVictimPseudonymCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        PseudonymRules.RequireReads(currentUser);
        var access = db.Access;

        // The person, on an incident the caller can read (a write that touches a record needs its read permission).
        var visibleIncidents = db.Incidents.WhereVisibleTo(access).Select(i => i.Id);
        var involvement = await db.NameInvolvements.AsNoTracking()
            .Where(i => i.Id == request.InvolvementId && i.AgencyId == agencyId
                        && i.OwnerType == InvolvementOwnerTypes.Incident && i.UnlinkedAtUtc == null
                        && visibleIncidents.Contains(i.OwnerId))
            .Select(i => new { i.Id, i.OwnerId, i.NameId, i.RoleId, i.Snapshot })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Involvement record not found.");

        // The role, read to decide: a role that cannot be read, or one not on the list (an agency's own roles included),
        // is treated as an offender's (D12(a), D13).
        var role = await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(p => p.Id == involvement.RoleId).Select(p => p.Value).FirstOrDefaultAsync(cancellationToken);
        if (role is null || !VictimPseudonyms.NonOffenderRoles.Contains(role))
            throw new InvalidOperationException("A pseudonym is recorded for a victim, a reporting party or a witness, not for a suspect, an arrestee or a role the agency defined.");

        if (await db.VictimPseudonyms.AnyAsync(p => p.InvolvementId == involvement.Id && p.WithdrawnAtUtc == null, cancellationToken))
            throw new InvalidOperationException(AlreadyRecorded);

        // Every name the person is known by, from the report's copy and the name record (read to decide: whatever the
        // caller can read, deleted and merged names included), so the pseudonym cannot give the true name away.
        var recorded = await db.Names.AsNoTracking().ReadToDecide(access)
            .Where(n => n.Id == involvement.NameId)
            .Select(n => new
            {
                n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName,
                Aliases = n.Aliases.Select(a => new { a.LastOrBusinessName, a.FirstName, a.MiddleName }).ToList(),
            })
            .FirstOrDefaultAsync(cancellationToken);
        // A pseudonym stands for a person (CCP ch. 58): an organization on the report, a business victim linked in its NIBRS
        // section among them (roadmap 1.13, D17), holds none, so the screens never withhold one.
        if ((recorded?.NameType ?? involvement.Snapshot?.NameType) == NameTypes.Business)
            throw new InvalidOperationException(OrganizationRefused);
        var snapshot = involvement.Snapshot;
        var names = new List<string?>
        {
            snapshot?.LastOrBusinessName, snapshot?.FirstName, snapshot?.MiddleName,
            recorded?.LastOrBusinessName, recorded?.FirstName, recorded?.MiddleName,
        };
        names.AddRange(recorded?.Aliases.SelectMany(a => new[] { a.LastOrBusinessName, a.FirstName, a.MiddleName }) ?? []);
        names.Add(string.Join(' ', new[] { snapshot?.FirstName, snapshot?.MiddleName, snapshot?.LastOrBusinessName }.Where(x => !string.IsNullOrWhiteSpace(x))));
        names.Add(string.Join(' ', new[] { recorded?.FirstName, recorded?.MiddleName, recorded?.LastOrBusinessName }.Where(x => !string.IsNullOrWhiteSpace(x))));
        // And every name their records had before (roadmap 1.29, D17), which an old narrative can still name them by; the record theirs was merged into counts too.
        var (known, survivorOf) = await ReleaseDecideReads.NamesAsync(db, access, [involvement.NameId], cancellationToken);
        var person = survivorOf.GetValueOrDefault(involvement.NameId, involvement.NameId);
        var earlier = await EarlierDetails.ReadAsync(db, await EarlierDetails.RecordsOfAsync(db, [person], cancellationToken), cancellationToken);
        foreach (var (last, first, middle) in earlier.GetValueOrDefault(person, EarlierDetails.None).Names.Select(n => n.Parts)
                     .Concat(known.Values.Select(n => ((string?)n.LastOrBusinessName, n.FirstName, n.MiddleName))))
            names.AddRange([last, first, middle, string.Join(' ', new[] { first, middle, last }.Where(x => !string.IsNullOrWhiteSpace(x)))]);

        var state = (await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken)).State;
        var now = DateTime.UtcNow;
        var pseudonym = VictimPseudonym.Record(
            tenant.GetJurisdictionId(), agencyId, involvement.Id, InvolvementOwnerTypes.Incident, involvement.OwnerId,
            involvement.NameId, request.Pseudonym, request.Basis, request.BasisCitation, request.FormReceivedOn,
            RequestRules.Today(zones, agencyId, now), VictimPseudonyms.For(state), names, tenant.GetUserId(), now);
        db.VictimPseudonyms.Add(pseudonym);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Two pseudonyms recorded for the person at once: the unique index on the one in force refused the second,
            // which is answered as a repeat is.
            if (await db.VictimPseudonyms.AsNoTracking()
                    .AnyAsync(p => p.InvolvementId == involvement.Id && p.WithdrawnAtUtc == null && p.Id != pseudonym.Id, cancellationToken))
                throw new InvalidOperationException(AlreadyRecorded, ex);
            throw;
        }
        return pseudonym.Id;
    }
}

public sealed class WithdrawVictimPseudonymHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<WithdrawVictimPseudonymCommand>
{
    public async Task Handle(WithdrawVictimPseudonymCommand request, CancellationToken cancellationToken)
    {
        RequestRules.RequireAgency(tenant);
        PseudonymRules.RequireReads(currentUser);
        var pseudonym = await PseudonymRules.FindAsync(db, request.Id, cancellationToken);
        pseudonym.EnsureVersion(request.ExpectedVersion);
        pseudonym.Withdraw(request.Reason, tenant.GetUserId(), DateTime.UtcNow);
        // A form loaded while the pseudonym was in force holds text screened by it; once withdrawn, nothing would tell that
        // copy, sent back unchanged, from the record's own text. Moving the versions refuses it as stale (roadmap 1.27 PR 3).
        // What the report says is unchanged, so this is neither frozen by its review nor a change by this user.
        await ScreenPseudonyms.MoveScreenedVersionsAsync(db, pseudonym.OwnerId, cancellationToken);
        db.ExemptNextSaveFromReviewFreeze(ReviewFreezeExemptions.PseudonymWithdrawal);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class RecordPseudonymDutyHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser)
    : IRequestHandler<RecordPseudonymDutyCommand>
{
    public async Task Handle(RecordPseudonymDutyCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        PseudonymRules.RequireReads(currentUser);
        var pseudonym = await PseudonymRules.FindAsync(db, request.Id, cancellationToken);
        pseudonym.EnsureVersion(request.ExpectedVersion);
        var now = DateTime.UtcNow;
        pseudonym.RecordDuty(request.Duty, request.OnDate, request.Note, RequestRules.Today(zones, agencyId, now), tenant.GetUserId(), now);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class GetIncidentPseudonymsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<GetIncidentPseudonymsQuery, IReadOnlyList<VictimPseudonymDto>>
{
    public async Task<IReadOnlyList<VictimPseudonymDto>> Handle(GetIncidentPseudonymsQuery request, CancellationToken cancellationToken)
    {
        RequestRules.RequireAgency(tenant);
        if (!currentUser.HasPermission(Permissions.IncidentRead))
            throw new UnauthorizedAccessException("Pseudonyms on an incident need permission to read incidents.");

        var access = db.Access;
        if (!await db.Incidents.AsNoTracking().WhereVisibleTo(access).AnyAsync(i => i.Id == request.IncidentId, cancellationToken))
            throw new InvalidOperationException("Incident record not found.");

        var rows = await db.VictimPseudonyms.AsNoTracking().WhereVisibleTo(access)
            .Where(p => p.OwnerId == request.IncidentId && p.WithdrawnAtUtc == null)
            .OrderBy(p => p.RecordedAtUtc)
            .ToListAsync(cancellationToken);
        return rows.Select(p => new VictimPseudonymDto(
            p.Id, p.InvolvementId, p.Pseudonym, p.Basis, VictimPseudonyms.Label(p.Basis), p.BasisCitation, p.FormReceivedOn,
            p.DutiesDone.OrderBy(d => d.OnDate).Select(d => new VictimPseudonymDutyDto(d.Duty, VictimPseudonyms.DutyLabel(d.Duty), d.OnDate, d.Note)).ToList(),
            p.OutstandingDuties, p.ContentVersion.ToString())).ToList();
    }
}
