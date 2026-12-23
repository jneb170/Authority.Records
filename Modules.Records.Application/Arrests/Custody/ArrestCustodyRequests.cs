using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Custody;

/// <summary>
/// What became of the arrested person (post-MVP item 5): where they went, the jail, the magistrate, the release, the consulate, and the
/// clocks that run from the arrest. Null when the arrest is not found; an arrest nobody has answered for has empty fields, the answers
/// to choose from and, for a few days, its clocks.
/// </summary>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetArrestCustodyQuery(Guid ArrestId) : IRequest<ArrestCustodyDto?>;

/// <param name="Answer">Where the person went, a code of <paramref name="Answers"/>; null while nobody has said.</param>
/// <param name="FacilityId">The jail, an item of the BookingFacility picklist.</param>
/// <param name="PlaceName">The hospital, or the agency they were turned over to.</param>
/// <param name="MedicalReleaseAt">When the hospital let them go.</param>
/// <param name="ProbableCauseAt">When a magistrate found probable cause, which can be before the person is seen, and on a warrant is before the arrest.</param>
/// <param name="ReleasedAt">When they left the agency's custody.</param>
/// <param name="ReleaseMethodId">How, an item of the CustodyReleaseMethod picklist.</param>
/// <param name="ForeignNational">Null while nobody has answered.</param>
/// <param name="CountryId">An item of the Country picklist.</param>
/// <param name="ConsularRightsAt">When the person was told that their consulate can be told of the arrest.</param>
/// <param name="Version">Names this record in a save; null while the arrest has none.</param>
/// <param name="TimeZoneId">The zone the times are shown in, the arrest's own: send it back as the save's entry zone.</param>
/// <param name="Answers">Every answer, with the fields asked under it; the fields of <paramref name="AlwaysAsked"/> are asked under all.</param>
/// <param name="Clocks">The clocks of a person the agency holds or held; empty for any other, and for a juvenile's arrest, whose custody
/// has its own rules.</param>
/// <param name="Warning">Where the arrest's type and the record say different things, what to look at: the type and the answer, or a finding of
/// probable cause before an arrest whose type is not made on a warrant. Nothing is changed or refused for it.</param>
/// <param name="AtFiling">What the answer says of the defendant's custody on a prosecutor filing, a code of that form's list; null when it does not say.</param>
public sealed record ArrestCustodyDto(
    string? Answer,
    Guid? FacilityId,
    string? PlaceName,
    CustodyTimeDto? BookedAt,
    CustodyTimeDto? MedicalReleaseAt,
    CustodyTimeDto? MagistrateAt,
    string? MagistrateName,
    CustodyTimeDto? ProbableCauseAt,
    CustodyTimeDto? ReleasedAt,
    Guid? ReleaseMethodId,
    bool AffidavitWritten,
    bool? ForeignNational,
    Guid? CountryId,
    CustodyTimeDto? ConsularRightsAt,
    CustodyTimeDto? ConsulateToldAt,
    Guid? Version,
    string TimeZoneId,
    IReadOnlyList<ArrestCustodyAnswerDto> Answers,
    IReadOnlyList<string> AlwaysAsked,
    ConsularNoticeDto ConsularNotice,
    IReadOnlyList<ArrestClockDto> Clocks,
    string? Warning,
    string? AtFiling);

/// <summary>A time of the custody record: the clock in the arrest's zone, that zone's label at the time ("CDT"), and the instant.</summary>
public sealed record CustodyTimeDto(DateTime At, string Zone, DateTime AtUtc);

/// <param name="Fields">The fields asked under this answer: <c>facility</c>, <c>place</c>, <c>booked-at</c>, <c>medical-release-at</c>,
/// <c>magistrate-at</c>, <c>magistrate-name</c>, <c>probable-cause-at</c>, <c>released-at</c>, <c>release-method</c>. A save that gives
/// another is refused.</param>
public sealed record ArrestCustodyAnswerDto(string Code, string Label, IReadOnlyList<string> Fields);

/// <summary>What the State Department asks of an agency that arrests a foreign national, and where its list of countries is.</summary>
public sealed record ConsularNoticeDto(string Text, string Url);

/// <param name="Kind"><c>magistrate</c> or <c>release</c>.</param>
/// <param name="State"><c>waiting</c> (not running until the hospital releases the person), <c>running</c>, <c>due</c>, <c>past</c>,
/// <c>met</c> or <c>metLate</c>.</param>
/// <param name="FromDayStart">The clock counts from the start of the arrest's day, because its time of day is not known: the hours are "up to".
/// False for one that counts from a medical release.</param>
/// <param name="LimitHours">The agency's limit; null where it has none, and only the hours gone are to be shown.</param>
/// <param name="DueAt">When the limit is reached.</param>
/// <param name="WarnAt">From when it is <c>due</c>.</param>
/// <param name="EndedAt">When what it waits for happened.</param>
/// <param name="Law">The state's law the limit rests on, with the law's own hours; null where none is on file.</param>
public sealed record ArrestClockDto(
    string Kind, string Label, string State, CustodyTimeDto? StartedAt, bool FromDayStart, int? LimitHours, CustodyTimeDto? DueAt,
    CustodyTimeDto? WarnAt, CustodyTimeDto? EndedAt, string? Law);

/// <summary>
/// Records what became of the arrested person, all of it: a part left out is cleared, and no answer clears the whole record. It is no
/// part of the officer's report, so the arrest's lock, an amendment and a new approval are not asked for, and a closed or approved
/// arrest takes it. An archived one does not.
/// </summary>
/// <param name="ExpectedVersion">The version the record was read with; null when the arrest had none.</param>
/// <param name="EntryTimeZoneId">The zone the times were typed in, as the read gave it; the arrest's own when left out.</param>
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record SaveArrestCustodyCommand(
    Guid ArrestId,
    Guid? ExpectedVersion,
    string? Answer,
    Guid? FacilityId = null,
    string? PlaceName = null,
    CustodyTime? BookedAt = null,
    CustodyTime? MedicalReleaseAt = null,
    CustodyTime? MagistrateAt = null,
    string? MagistrateName = null,
    CustodyTime? ProbableCauseAt = null,
    CustodyTime? ReleasedAt = null,
    Guid? ReleaseMethodId = null,
    bool AffidavitWritten = false,
    // Whether the person is a foreign national, and of which country, is not kept in the audit log.
    [property: AuditRedact(AuditMask.Omit)] bool? ForeignNational = null,
    [property: AuditRedact(AuditMask.Omit)] Guid? CountryId = null,
    CustodyTime? ConsularRightsAt = null,
    CustodyTime? ConsulateToldAt = null,
    string? EntryTimeZoneId = null) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

/// <summary>A time typed on the clock of the zone the screen showed.</summary>
/// <param name="Choice">Which of the two, for a time that happens twice when daylight saving time ends.</param>
public sealed record CustodyTime(DateTime At, AmbiguousTimeChoice? Choice = null);

public sealed class SaveArrestCustodyValidator : AbstractValidator<SaveArrestCustodyCommand>
{
    public SaveArrestCustodyValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty().WithMessage("Arrest is required.");
        RuleFor(x => x.EntryTimeZoneId).Must(EntryTimeZone.IsValid).WithMessage(EntryTimeZone.InvalidMessage);
        // What each answer takes, and the order of the times, are the record's own rules (ArrestCustody), refused by field.
    }
}

public sealed class GetArrestCustodyHandler(IApplicationDbContext db, TimeProvider? clock = null) : IRequestHandler<GetArrestCustodyQuery, ArrestCustodyDto?>
{
    private const string ConsularText =
        "Tell the person without delay that their consulate can be told of the arrest, and tell it without delay if they ask. For some " +
        "countries the consulate must be told whether or not the person asks: check the State Department's list.";

    private const string ConsularUrl = "https://travel.state.gov/content/travel/en/consularnotification.html";

    private static readonly IReadOnlyList<ArrestCustodyAnswerDto> Answers =
        [.. ArrestCustodyAnswers.All.Select(a => new ArrestCustodyAnswerDto(a.Code, a.Label, ArrestCustodyAnswers.FieldsOf(a.Code)))];

    public async Task<ArrestCustodyDto?> Handle(GetArrestCustodyQuery request, CancellationToken cancellationToken)
    {
        // As the arrest's own read finds it: visible to the caller (the agency, tenant and record-restriction filters apply).
        var arrest = await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(a => a.Id == request.ArrestId, cancellationToken);
        if (arrest is null)
            return null;

        var settings = await AgencySettings.ReadAsync(db, arrest.AgencyId, cancellationToken);
        var stored = await db.ArrestCustodies.AsNoTracking().FirstOrDefaultAsync(c => c.ArrestId == arrest.Id, cancellationToken);
        var record = stored?.Entry ?? ArrestCustodyEntry.Empty;
        var zone = CustodyTimes.ZoneOf(arrest, settings);
        CustodyTimeDto? Time(DateTime? utc) => CustodyTimes.Dto(utc, zone);

        var nowUtc = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var arrestedAtUtc = CustodyTimes.StartOf(arrest, settings);
        var clocks = await ArrestsHeld.ClocksAsync(db, arrest.AgencyId, settings, arrest.Id, arrest.Status, arrest.ArrestTypeId,
            arrestedAtUtc, record, nowUtc, cancellationToken);
        return new ArrestCustodyDto(
            record.Answer, record.FacilityId, record.PlaceName, Time(record.BookedAtUtc), Time(record.MedicalReleaseAtUtc), Time(record.MagistrateAtUtc),
            record.MagistrateName, Time(record.ProbableCauseAtUtc), Time(record.ReleasedAtUtc), record.ReleaseMethodId, record.AffidavitWritten,
            record.ForeignNational, record.CountryId, Time(record.ConsularRightsAtUtc), Time(record.ConsulateToldAtUtc),
            stored?.CustodyVersion, AgencyTimeZone.IanaId(zone), Answers, ArrestCustodyFields.Always, new ConsularNoticeDto(ConsularText, ConsularUrl),
            [.. clocks.Select(c => Dto(c, arrest.ArrestedAtTimeUnknown && c.StartedAtUtc == arrestedAtUtc, settings.State, Time))],
            await WarningAsync(arrest, record, arrestedAtUtc, settings, cancellationToken),
            record.Answer is { } answer && ArrestCustodyAnswers.Holding.Contains(answer) && record.ReleasedAtUtc is null ? CaseFilings.InCustody : null);
    }

    private static ArrestClockDto Dto(ArrestClock clock, bool fromDayStart, StateProfile state, Func<DateTime?, CustodyTimeDto?> time)
    {
        var release = clock.Kind == ArrestClockKind.Release;
        return new ArrestClockDto(
            release ? "release" : "magistrate",
            release ? "Release, if no magistrate finds probable cause" : "Seen by a magistrate",
            clock.State switch
            {
                ArrestClockState.Waiting => "waiting",
                ArrestClockState.Running => "running",
                ArrestClockState.Due => "due",
                ArrestClockState.Past => "past",
                ArrestClockState.Met => "met",
                _ => "metLate",
            },
            time(clock.StartedAtUtc), fromDayStart, clock.LimitHours, time(clock.DueAtUtc), time(clock.WarnAtUtc), time(clock.EndedAtUtc),
            Law(clock, state));
    }

    /// <summary>The law of the agency's own state, with the hours the law sets: the agency's limit may be shorter.</summary>
    private static string? Law(ArrestClock clock, StateProfile state) =>
        (clock.Kind, clock.Felony) switch
        {
            (ArrestClockKind.Magistrate, _) => Cited(state.ArrestMagistrateAuthority, state.ArrestMagistrateHours),
            (_, true) => Cited(state.ArrestFelonyReleaseAuthority, state.ArrestFelonyReleaseHours),
            _ => Cited(state.ArrestMisdemeanorReleaseAuthority, state.ArrestMisdemeanorReleaseHours),
        };

    private static string? Cited(string? authority, int? hours) => authority is null ? null : $"{authority}: {hours} hours";

    /// <summary>
    /// The arrest's type says whether the person was taken into custody (the agency's map of its types to NIBRS data element 43), and so
    /// does the answer. Where the two disagree the report to the state would be wrong, so it is said; which one is wrong is the officer's to know.
    /// So is a finding of probable cause before the arrest, which stops the release limit, where the type is not one made on a warrant.
    /// </summary>
    private async Task<string?> WarningAsync(Arrest arrest, ArrestCustodyEntry record, DateTime arrestedAtUtc, AgencySettings settings, CancellationToken cancellationToken)
    {
        var type = arrest.ArrestTypeId is not { } typeId ? null
            : await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(p => p.Id == typeId && p.AgencyId == arrest.AgencyId).Select(p => new { p.Value, p.Label }).FirstOrDefaultAsync(cancellationToken);
        string?[] warnings = [Disagreement(type?.Value, type?.Label, record.Answer, settings), FoundBefore(type?.Value, record, arrestedAtUtc, settings)];
        return warnings.Any(w => w is not null) ? string.Join(" ", warnings.Where(w => w is not null)) : null;
    }

    private static string? Disagreement(string? type, string? label, string? answer, AgencySettings settings)
    {
        var code = NibrsArrestTypeMap.FromConfigValue(settings.Effective(ConfigurationKeys.NibrsArrestTypeMap)).CodeFor(type);
        if (code is null || code == NibrsArrestTypes.OtherAgency)
            return null;
        return (code == NibrsCodes.SummonedOrCited, answer) switch
        {
            (true, ArrestCustodyAnswers.Jail or ArrestCustodyAnswers.Hospital) =>
                $"The arrest type \"{label}\" is for a person who was not taken into custody, but this says they were.",
            (false, ArrestCustodyAnswers.CitedAndReleased) =>
                $"The arrest type \"{label}\" is for a person taken into custody, but this says they were cited and released.",
            _ => null,
        };
    }

    private static string? FoundBefore(string? type, ArrestCustodyEntry record, DateTime arrestedAtUtc, AgencySettings settings)
    {
        if (!(record.ProbableCauseAtUtc < CustodyTimes.Minute(arrestedAtUtc))
            || (type is not null && ArrestWarrantTypes.FromSetting(settings.Effective(ConfigurationKeys.ArrestWarrantTypes)).Contains(type)))
            return null;
        // Only an agency that has a release limit is told that none runs.
        var limits = ArrestsHeld.Limits(settings);
        var none = (limits.MisdemeanorReleaseHours ?? limits.FelonyReleaseHours) is null ? "" : ", so no release limit runs";
        return $"Probable cause is recorded as found before the arrest, as it is for a warrant{none}. If there was no warrant, correct that time.";
    }
}

public sealed class SaveArrestCustodyHandler(
    IApplicationDbContext db, ITenantProvider tenant, ILocalTimeEntryPolicyProvider? entryPolicies = null, TimeProvider? clock = null)
    : IRequestHandler<SaveArrestCustodyCommand>
{
    public const string ArchivedCode = ArrestCustody.CodePrefix + "archived";

    public async Task Handle(SaveArrestCustodyCommand request, CancellationToken cancellationToken)
    {
        var arrest = await db.Arrests.WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(a => a.Id == request.ArrestId && !a.IsDeleted, cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");
        // Held before anything is asked, so the arrest is not archived, nor its time moved, underneath this save.
        db.TouchConcurrencyToken(arrest);
        if (arrest.Status == RecordStatus.Archived)
            throw new DomainException(ArchivedCode, "This arrest is archived, so its custody record can no longer be changed.");

        var stored = await db.ArrestCustodies.FirstOrDefaultAsync(c => c.ArrestId == arrest.Id, cancellationToken);
        ArrestCustody.EnsureVersion(stored, request.ExpectedVersion);
        var before = stored?.Entry ?? ArrestCustodyEntry.Empty;

        await EnsureChoiceAsync(arrest.AgencyId, PicklistTypes.BookingFacility, request.FacilityId, before.FacilityId, ArrestCustodyFields.Facility, "jail", cancellationToken);
        await EnsureChoiceAsync(arrest.AgencyId, PicklistTypes.CustodyReleaseMethod, request.ReleaseMethodId, before.ReleaseMethodId, ArrestCustodyFields.ReleaseMethod, "way of release", cancellationToken);
        await EnsureChoiceAsync(arrest.AgencyId, PicklistTypes.Country, request.CountryId, before.CountryId, ArrestCustodyFields.Country, "country", cancellationToken);

        var settings = await AgencySettings.ReadAsync(db, arrest.AgencyId, cancellationToken);
        var zone = EntryTimeZone.Resolve(request.EntryTimeZoneId, () => null) ?? CustodyTimes.ZoneOf(arrest, settings);
        // As the arrest's own time is read: in the zone the screen showed, by the agency's rule for a time that happens twice or never.
        // A time sent back as it was shown is the one stored.
        DateTime? Read(CustodyTime? typed, DateTime? was, string property) =>
            typed is null ? null
            : was is { } kept && typed.Choice is null && AgencyLocalTime.FromUtc(kept, zone).Local == typed.At ? kept
            : EnteredRecordTime.Read(typed.At, zone, typed.Choice, entryPolicies, arrest.AgencyId, property)?.Utc;

        var entry = new ArrestCustodyEntry(
            string.IsNullOrWhiteSpace(request.Answer) ? null : request.Answer.Trim(), request.FacilityId, request.PlaceName,
            Read(request.BookedAt, before.BookedAtUtc, nameof(request.BookedAt)),
            Read(request.MedicalReleaseAt, before.MedicalReleaseAtUtc, nameof(request.MedicalReleaseAt)),
            Read(request.MagistrateAt, before.MagistrateAtUtc, nameof(request.MagistrateAt)),
            request.MagistrateName,
            Read(request.ProbableCauseAt, before.ProbableCauseAtUtc, nameof(request.ProbableCauseAt)),
            Read(request.ReleasedAt, before.ReleasedAtUtc, nameof(request.ReleasedAt)),
            request.ReleaseMethodId, request.AffidavitWritten, request.ForeignNational, request.CountryId,
            Read(request.ConsularRightsAt, before.ConsularRightsAtUtc, nameof(request.ConsularRightsAt)),
            Read(request.ConsulateToldAt, before.ConsulateToldAtUtc, nameof(request.ConsulateToldAt)));

        var custody = stored ?? new ArrestCustody(arrest.JurisdictionId, arrest.AgencyId, arrest.Id);
        var nowUtc = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        if (!custody.Set(entry, CustodyTimes.Minute(CustodyTimes.StartOf(arrest, settings)), nowUtc, tenant.GetUserId()))
            return;
        if (stored is null)
            db.ArrestCustodies.Add(custody);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>An active item of the arrest's agency's list, or the one stored, which may have been switched off since.</summary>
    private async Task EnsureChoiceAsync(
        Guid agencyId, string picklist, Guid? chosen, Guid? stored, string field, string name, CancellationToken cancellationToken)
    {
        if (chosen is not { } id || id == stored)
            return;
        if (!await db.PicklistItems.AnyAsync(p => p.Id == id && p.AgencyId == agencyId && p.PicklistType == picklist && p.IsActive, cancellationToken))
            throw new DomainException(ArrestCustody.CodePrefix + field, $"That {name} is not an active choice in this agency's list.");
    }
}

/// <summary>The arrest's own zone and start, which every time of its custody record is read by.</summary>
internal static class CustodyTimes
{
    public static TimeZoneInfo ZoneOf(Arrest arrest, AgencySettings settings)
    {
        var agencyZone = ArrestsHeld.AgencyZone(settings);
        return RecordTimeZone.Resolve(arrest.TimeZoneId, agencyZone) ?? agencyZone;
    }

    /// <summary>
    /// The arrest's instant, which is the start of its day where its time of day is not known. It is not worked out yet on a row #134's
    /// backfill has not reached, which is then read in the agency's zone.
    /// </summary>
    public static DateTime StartOf(Arrest arrest, AgencySettings settings) => DateTime.SpecifyKind(
        arrest.ArrestedAtUtc ?? AgencyLocalTime.FromLocal(arrest.ArrestedAt, ArrestsHeld.AgencyZone(settings)).Utc, DateTimeKind.Utc);

    /// <summary>The minute a time falls in: a typed time has no seconds, so one in the arrest's own minute is not before it.</summary>
    public static DateTime Minute(DateTime utc) => utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMinute));

    public static CustodyTimeDto? Dto(DateTime? utc, TimeZoneInfo zone)
    {
        if (utc is not { } instant)
            return null;
        var time = AgencyLocalTime.FromUtc(instant, zone);
        return new CustodyTimeDto(time.Local, time.ZoneLabel, time.Utc);
    }
}
