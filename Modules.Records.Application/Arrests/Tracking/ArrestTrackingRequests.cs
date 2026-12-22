using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Tracking;

/// <summary>
/// The numbers that follow an arrest to the jail, the state and the court (post-MVP item 5): its booking number, state
/// tracking number (a TRN in Texas), SID and each charge's number within it (a TRS). Null when the arrest is not found; an
/// arrest with none answers with empty fields and the state's names for them.
/// </summary>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetArrestTrackingQuery(Guid ArrestId) : IRequest<ArrestTrackingDto?>;

/// <param name="Version">Names these numbers in a save; null while the arrest has none.</param>
/// <param name="ChargeNumbers">Each charge line that has numbers, with them; null for a reader who may not look up charges.</param>
/// <param name="SameNumber">Other arrests the reader may see that carry the same state tracking number (D8): one arrest has one, so it is worth a look.</param>
/// <param name="MissingDueOn">When the arrest still lacks the state tracking number its charges need, the day its report is due at the
/// state (<see cref="ArrestsLackingNumber"/>); null when it lacks none.</param>
public sealed record ArrestTrackingDto(
    string? BookingNumber,
    string? StateTrackingNumber,
    string? StateIdNumber,
    IReadOnlyList<ArrestChargeNumbersDto>? ChargeNumbers,
    Guid? Version,
    ArrestTrackingLabels Labels,
    IReadOnlyList<ArrestSameNumberDto> SameNumber,
    DateOnly? MissingDueOn);

public sealed record ArrestChargeNumbersDto(Guid LineId, IReadOnlyList<string> Numbers);

public sealed record ArrestSameNumberDto(Guid ArrestId, long RecordNumber, string? ArrestNum);

/// <summary>
/// What the agency's state calls the numbers ("Tracking number (TRN)" in Texas), and what each looks like where the state's format
/// is on file; the hints are null elsewhere.
/// </summary>
public sealed record ArrestTrackingLabels(
    string StateTrackingNumber, string ShortStateTrackingNumber, string StateIdNumber, string ChargeNumber, string ShortChargeNumber,
    string? StateTrackingNumberHint, string? StateIdNumberHint, string? ChargeNumberHint)
{
    public static ArrestTrackingLabels From(ArrestTrackingRules rules) =>
        new(rules.NumberLabel, rules.ShortNumberLabel, rules.StateIdLabel, rules.SuffixLabel, rules.ShortSuffixLabel,
            rules.NumberHint, rules.StateIdHint, rules.SuffixHint);
}

/// <summary>
/// Records the numbers, all of them: one left out is cleared. They are no part of the officer's report, so the arrest's lock,
/// an amendment and a new approval are not asked for, and a closed or approved arrest takes them (D4). An archived one does not.
/// </summary>
/// <param name="ExpectedVersion">The version the numbers were read with; null when the arrest had none.</param>
/// <param name="ChargeNumbers">Every charge line's numbers; null leaves them as they are.</param>
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record SaveArrestTrackingCommand(
    Guid ArrestId,
    Guid? ExpectedVersion,
    string? BookingNumber,
    string? StateTrackingNumber,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.StateIdNumber)] string? StateIdNumber,
    IReadOnlyList<ArrestChargeNumbersInput>? ChargeNumbers = null) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

public sealed record ArrestChargeNumbersInput(Guid LineId, IReadOnlyList<string>? Numbers);

public sealed class SaveArrestTrackingValidator : AbstractValidator<SaveArrestTrackingCommand>
{
    public SaveArrestTrackingValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty().WithMessage("Arrest is required.");
        // Only how much may be sent: what each number must look like is the agency's state's to say, in the handler.
        RuleFor(x => x.ChargeNumbers).Must(lines => lines is null || lines.Count <= ArrestChargeInputRules.MaxLines
                && lines.Sum(l => l?.Numbers?.Count ?? 0) <= ArrestChargeInputRules.MaxLines * ArrestChargeLink.MaxCounts)
            .WithMessage($"An arrest takes at most {ArrestChargeInputRules.MaxLines} charges.");
        RuleForEach(x => x.ChargeNumbers).Must(l => l is not null && l.LineId != Guid.Empty)
            .WithMessage("Name the charge each number is for.");
    }
}

public sealed class GetArrestTrackingHandler(IApplicationDbContext db, ICurrentUserContext currentUser)
    : IRequestHandler<GetArrestTrackingQuery, ArrestTrackingDto?>
{
    public async Task<ArrestTrackingDto?> Handle(GetArrestTrackingQuery request, CancellationToken cancellationToken)
    {
        // As the arrest's own read finds it: visible to the caller (the agency, tenant and record-restriction filters apply).
        var arrest = await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(a => a.Id == request.ArrestId).Select(a => new { a.Id, a.AgencyId, a.ArrestedAt }).FirstOrDefaultAsync(cancellationToken);
        if (arrest is null)
            return null;

        var settings = await AgencySettings.ReadAsync(db, arrest.AgencyId, cancellationToken);
        var rules = settings.State.ArrestTracking;
        var numbers = await db.ArrestTrackings.AsNoTracking().FirstOrDefaultAsync(t => t.ArrestId == arrest.Id, cancellationToken);
        var same = numbers?.StateTrackingNumber is { } number
            ? await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(a => a.Id != arrest.Id && !a.IsDeleted
                    && db.ArrestTrackings.Any(t => t.ArrestId == a.Id && t.AgencyId == arrest.AgencyId && t.StateTrackingNumber == number))
                .OrderBy(a => a.RecordNumber)
                .Select(a => new ArrestSameNumberDto(a.Id, a.RecordNumber, a.ArrestNum))
                .Take(MaxSameNumber).ToListAsync(cancellationToken)
            : [];

        return new ArrestTrackingDto(
            numbers?.BookingNumber, numbers?.StateTrackingNumber, numbers?.StateIdNumber,
            !currentUser.HasPermission(Permissions.ChargeRead) ? null
                : (numbers?.Suffixes ?? []).GroupBy(s => s.ArrestChargeLinkId)
                    .Select(g => new ArrestChargeNumbersDto(g.Key, g.Select(s => s.Suffix).Order(StringComparer.Ordinal).ToList())).ToList(),
            numbers?.NumbersVersion, ArrestTrackingLabels.From(rules), same,
            (await ArrestsLackingNumber.AmongAsync(db, settings, [arrest.Id], cancellationToken)).Count > 0
                ? ArrestsLackingNumber.DueOn(arrest.ArrestedAt, settings) : null);
    }

    private const int MaxSameNumber = 10;
}

public sealed class SaveArrestTrackingHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<SaveArrestTrackingCommand>
{
    public const string ArchivedCode = "arrest.tracking.archived";

    public async Task Handle(SaveArrestTrackingCommand request, CancellationToken cancellationToken)
    {
        if (request.ChargeNumbers is not null && !currentUser.HasPermission(Permissions.ChargeRead))
            throw new UnauthorizedAccessException("Recording each charge's number needs permission to look up charges.");

        var arrest = await db.Arrests.WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(a => a.Id == request.ArrestId && !a.IsDeleted, cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");
        // Held before anything is asked, so a save of the arrest's charges, or of its numbers, after this one asked makes this
        // one a conflict.
        db.TouchConcurrencyToken(arrest);
        if (arrest.Status == RecordStatus.Archived)
            throw new DomainException(ArchivedCode, "This arrest is archived, so its numbers can no longer be changed.");

        var stored = await db.ArrestTrackings.FirstOrDefaultAsync(t => t.ArrestId == arrest.Id, cancellationToken);
        ArrestTracking.EnsureVersion(stored, request.ExpectedVersion);
        var lines = request.ChargeNumbers is null
            ? []
            : await db.ArrestChargeLinks.AsNoTracking().Where(l => l.ArrestId == arrest.Id).ToListAsync(cancellationToken);
        var rules = (await AgencyStateSettings.GetAsync(db, arrest.AgencyId, cancellationToken)).State.ArrestTracking;

        var numbers = stored ?? new ArrestTracking(arrest.JurisdictionId, arrest.AgencyId, arrest.Id);
        if (!numbers.Set(request.BookingNumber, request.StateTrackingNumber, request.StateIdNumber, lines,
                request.ChargeNumbers?.Select(l => (l.LineId, l.Numbers ?? [])).ToList(), rules, tenant.GetUserId()))
            return;
        if (stored is null)
            db.ArrestTrackings.Add(numbers);
        await db.SaveChangesAsync(cancellationToken);
    }
}
