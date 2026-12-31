using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>Why a row of the lookup log tells its reader no more than who, when, which kind and how it ended (roadmap 1G.1, D18, D32).</summary>
public enum LookupWithheld
{
    None = 0,

    /// <summary>It was run for a record the reader may not see.</summary>
    RestrictedRecord,

    /// <summary>It may tell the true name of a victim who has a pseudonym.</summary>
    ProtectedName,
}

/// <summary>One lookup in the log. Nothing of an answer: the log holds none.</summary>
/// <param name="AskedBy">Who ran it, by name.</param>
/// <param name="Ended">How it ended, in words.</param>
/// <param name="Withheld">Not None: the record, the reason, "run for" and what was asked are withheld from this reader.</param>
/// <param name="WithheldWords">The words that stand in their place.</param>
/// <param name="Record">The record it was run for; null where there is none, or it is withheld.</param>
/// <param name="Reason">The reason as typed.</param>
/// <param name="RunFor">The colleague who asked for it, by name.</param>
/// <param name="HoldsAsked">What was asked can be opened by this reader. A refused lookup kept none of it.</param>
/// <param name="Unreadable">What was asked and a typed reason are in the log and cannot be read: the key that opens them is gone.</param>
public sealed record LookupLogRowDto(
    Guid Id, DateTime AskedAtUtc, Guid AskedByUserId, string AskedBy, LookupKind Kind, LookupOutcome Outcome, LookupRefusal Refusal, string Ended, DateTime? HandedOverAtUtc,
    IReadOnlyList<LookupLogSourceDto> Sources, LookupWithheld Withheld, string? WithheldWords, LookupLogRecordDto? Record, string? Reason, string? RunFor, bool HoldsAsked,
    bool Unreadable) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Lookup, Id);

    public override string ToString() => $"(lookup {Id} in the log)";
}

/// <param name="Words">Where it stands, in words. Never what it answered.</param>
/// <param name="ShownAtUtc">When its answer was first shown to the person who asked.</param>
/// <param name="ArrivedAfterUtc">When something of it came after the answers were dropped (D35).</param>
public sealed record LookupLogSourceDto(
    string Name, LookupSourceState State, string Words, DateTime? EndedAtUtc, DateTime? ShownAtUtc, DateTime? ArrivedAfterUtc);

/// <param name="Number">The number people know it by; null for one that is not there any more.</param>
/// <param name="CanOpen">It has a page this reader can open.</param>
public sealed record LookupLogRecordDto(string Type, Guid Id, string? Number, bool CanOpen);

/// <summary>
/// The identifier the log is searched by: one of these, whole (roadmap 1G.1, D11, D18). It finds what was typed, as the log normalizes it, and nothing else: not a name spelled another way,
/// and a plate or a license whatever the state beside it. The audit row keeps a token of it.
/// </summary>
public sealed record LookupLogFind
{
    [AuditRedact(AuditMask.Token, AuditIdentifier.PlateNumber)] public string? PlateNumber { get; init; }

    /// <summary>A VIN, a serial number or an owner-applied number.</summary>
    [AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)] public string? SerialNumber { get; init; }
    [AuditRedact(AuditMask.Token, AuditIdentifier.DriversLicenseNumber)] public string? DriversLicenseNumber { get; init; }
    [AuditRedact(AuditMask.Token, AuditIdentifier.SocialSecurityNumber)] public string? SocialSecurityNumber { get; init; }
    [AuditRedact(AuditMask.Token, AuditIdentifier.FbiNumber)] public string? FbiNumber { get; init; }
    [AuditRedact(AuditMask.Token, AuditIdentifier.StateIdNumber)] public string? StateIdNumber { get; init; }

    /// <summary>A boat's registration or hull number.</summary>
    [AuditRedact(AuditMask.Token, AuditIdentifier.BoatNumber)] public string? BoatNumber { get; init; }

    /// <summary>With <see cref="DateOfBirth"/>: neither finds anything by itself.</summary>
    [AuditRedact(AuditMask.Omit)] public string? LastName { get; init; }
    [AuditRedact(AuditMask.Omit)] public DateOnly? DateOfBirth { get; init; }

    /// <summary>The two as one, for the audit row.</summary>
    [JsonIgnore, AuditRedact(AuditMask.Token, AuditIdentifier.SurnameAndBirthDate)]
    public string? SurnameAndBirthDate => !string.IsNullOrWhiteSpace(LastName) && DateOfBirth is { } born ? LookupFields.SurnameAndBirthDate(LastName, born) : null;

    /// <summary>The identifiers filled in, with the kind of each.</summary>
    internal IReadOnlyList<(AuditIdentifier Kind, string Value, string Words)> Given()
    {
        var given = new List<(AuditIdentifier, string, string)>();
        Add(AuditIdentifier.PlateNumber, PlateNumber, "a plate");
        Add(AuditIdentifier.SerialNumber, SerialNumber, "a VIN, serial or owner-applied number");
        Add(AuditIdentifier.DriversLicenseNumber, DriversLicenseNumber, "a driver license number");
        Add(AuditIdentifier.SocialSecurityNumber, SocialSecurityNumber, "a Social Security number");
        Add(AuditIdentifier.FbiNumber, FbiNumber, "an FBI number");
        Add(AuditIdentifier.StateIdNumber, StateIdNumber, "a state ID number");
        Add(AuditIdentifier.BoatNumber, BoatNumber, "a boat's registration or hull number");
        Add(AuditIdentifier.SurnameAndBirthDate, SurnameAndBirthDate, "a last name with a date of birth");
        return given;

        void Add(AuditIdentifier kind, string? value, string words)
        {
            if (!string.IsNullOrWhiteSpace(value))
                given.Add((kind, value, words));
        }
    }

    public override string ToString() => "(what the lookup log is searched by)";
}

/// <summary>Which lookups of the log are asked for: by the page, its print and its export.</summary>
public interface ILookupLogFilter
{
    /// <summary>Who ran them.</summary>
    Guid? AskedByUserId { get; }

    LookupKind? Kind { get; }
    LookupOutcome? Outcome { get; }

    /// <summary>The first day, on the agency's calendar; null for the first there is.</summary>
    DateOnly? From { get; }

    DateOnly? To { get; }
    LookupLogFind? Find { get; }
}

internal static class LookupLogFilterRules
{
    public static void AddLookupLogFilterRules<T>(this AbstractValidator<T> validator) where T : ILookupLogFilter
    {
        validator.RuleFor(x => x.AskedByUserId).Must(id => id != Guid.Empty).WithMessage("Choose a person.");
        validator.RuleFor(x => x.Outcome).IsInEnum().When(x => x.Outcome is not null);
        validator.AddLookupDayRules(x => x.Kind, x => x.From, x => x.To);
        // Said of the whole, and without the value: a failure is told in the answer and may be logged.
        validator.RuleFor(x => x.Find).Must(f => f is null || f.Given().Count == 1 && (f.SurnameAndBirthDate is not null || (string.IsNullOrWhiteSpace(f.LastName) && f.DateOfBirth is null)))
            .WithMessage("Search by one number, or by a last name with a date of birth.");
        validator.RuleFor(x => x.Find).Must(f => f is null || f.Given().All(g => g.Value.Length <= AuditIdentifierLookups.MaxLength))
            .WithMessage($"What is searched by has up to {AuditIdentifierLookups.MaxLength} characters.");
    }

    public static void AddLookupDayRules<T>(this AbstractValidator<T> validator, Func<T, LookupKind?> kind, Func<T, DateOnly?> from, Func<T, DateOnly?> to)
    {
        validator.RuleFor(x => x).Must(x => kind(x) is not { } k || Enum.IsDefined(k)).OverridePropertyName("Kind").WithMessage("Choose a kind of lookup.");
        validator.RuleFor(x => x).Must(x => Possible(from(x))).OverridePropertyName("From").WithMessage("Choose a date from 1900 on.");
        validator.RuleFor(x => x).Must(x => Possible(to(x))).OverridePropertyName("To").WithMessage("Choose a date from 1900 on.");
        validator.RuleFor(x => x).Must(x => to(x) is not { } last || from(x) is not { } first || last >= first).OverridePropertyName("To").WithMessage("The last day is before the first.");
    }

    private static bool Possible(DateOnly? day) => day is null || day.Value.Year is >= 1900 and <= 9000;
}

/// <summary>A lookup as one reader may be told of it.</summary>
/// <param name="Record">The record it was run for, where there is one that is told.</param>
/// <param name="Text">What was asked, the typed reason and the typed "run for"; null where they are withheld, were never kept, or cannot be read.</param>
/// <param name="Protection">Whose protected name it may tell, for the audit row of its opening.</param>
internal sealed record LookupAsRead(
    Lookup Row, LookupWithheld Withheld, ReasonRecord? Record, LookupAskedText? Text, bool Unreadable, LookupProtectedNames.Judgement Protection)
{
    public override string ToString() => $"(lookup {Row.Id} as read)";
}

/// <summary>
/// Reads the lookup log for one reader (roadmap 1G.1, D11, D18, D32): every way out of the log goes through <see cref="ReadAsync"/>, which decides what each row tells before anything of
/// it is opened, so the page, its search, the opening, the print and the export withhold the same.
/// </summary>
internal sealed class LookupLogReading(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IUserLookupService users, IFieldProtector protector, IAuditIdentifierTokenLookup? tokens,
    AuditIdentifierLookupLimiter? limiter, LookupLogUse use, bool ownList = false)
{
    public const string UnknownUser = "Unknown user";

    /// <summary>How many rows are read and judged at a time where a search has to judge all it finds.</summary>
    private const int AtATime = 500;

    private readonly Guid _agencyId = tenant.GetAgencyId();
    private readonly Guid _me = tenant.GetUserId();
    private LookupProtectedNames? _names;

    /// <summary>
    /// One page of what is asked for, the latest first. A search by an identifier first judges everything it finds and leaves out what is withheld from this reader, so neither a row nor
    /// the count tells them of a lookup by what they may not know; without one, a withheld row is listed and tells who, when, which kind and how it ended.
    /// </summary>
    public async Task<PagedResult<LookupAsRead>> PageAsync(ILookupLogFilter filter, int pageNumber, int pageSize, CancellationToken cancellationToken)
    {
        if (filter.Find is not null)
        {
            var found = await FoundAsync(filter, int.MaxValue, cancellationToken);
            var last = Math.Max(1, (int)Math.Ceiling(found.Count / (double)pageSize));
            var page = Math.Clamp(pageNumber, 1, last);
            return new PagedResult<LookupAsRead>(found.Skip((page - 1) * pageSize).Take(pageSize).ToList(), found.Count, page, pageSize);
        }
        return await PageOfAsync(await AskedAsync(filter, cancellationToken), pageNumber, pageSize, cancellationToken);
    }

    public async Task<PagedResult<LookupAsRead>> PageOfAsync(IQueryable<Lookup> asked, int pageNumber, int pageSize, CancellationToken cancellationToken)
    {
        var (rows, total, page) = await NewestFirst(asked).ReadPageAsync(pageNumber, pageSize, cancellationToken);
        return new PagedResult<LookupAsRead>(await ReadAsync(rows, cancellationToken), total, page, pageSize);
    }

    /// <summary>All of what is asked for, as <see cref="PageAsync"/> tells it, and one more than <paramref name="most"/> where there are more.</summary>
    public async Task<IReadOnlyList<LookupAsRead>> AllAsync(ILookupLogFilter filter, int most, CancellationToken cancellationToken) =>
        filter.Find is not null
            ? await FoundAsync(filter, most, cancellationToken)
            : await ReadAsync(await NewestFirst(await AskedAsync(filter, cancellationToken)).Take(most + 1).ToListAsync(cancellationToken), cancellationToken);

    /// <summary>The agency's lookups.</summary>
    public IQueryable<Lookup> OfAgency() => db.Lookups.AsNoTracking().Where(l => l.AgencyId == _agencyId);

    /// <summary>Those of <paramref name="kind"/>, asked between two days of the agency's calendar.</summary>
    public async Task<IQueryable<Lookup>> BetweenAsync(IQueryable<Lookup> asked, LookupKind? kind, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        if (kind is { } k)
            asked = asked.Where(l => l.Kind == k);
        if (from is null && to is null)
            return asked;
        var zone = AgencyTimeZone.FromConfigValue((await AgencySettings.ReadAsync(db, _agencyId, cancellationToken)).Effective(ConfigurationKeys.TimeZoneId));
        if (from is { } first)
        {
            var start = AgencyTimeZone.DayStartUtc(first, zone);
            asked = asked.Where(l => l.AskedAtUtc >= start);
        }
        if (to is { } last)
        {
            var end = AgencyTimeZone.DayStartUtc(last.AddDays(1), zone);
            asked = asked.Where(l => l.AskedAtUtc < end);
        }
        return asked;
    }

    /// <summary>With what a row needs to be told, in the one order of the log.</summary>
    public static IQueryable<Lookup> NewestFirst(IQueryable<Lookup> asked) =>
        asked.Include(l => l.Sources).Include(l => l.Tokens).OrderByDescending(l => l.AskedAtUtc).ThenByDescending(l => l.Id);

    /// <summary>By what every row tells to every reader: nothing here may be of what a row can withhold.</summary>
    private async Task<IQueryable<Lookup>> AskedAsync(ILookupLogFilter filter, CancellationToken cancellationToken)
    {
        var asked = OfAgency();
        if (filter.AskedByUserId is { } by)
            asked = asked.Where(l => l.AskedByUserId == by);
        if (filter.Outcome is { } outcome)
            asked = asked.Where(l => l.Outcome == outcome);
        return await BetweenAsync(asked, filter.Kind, filter.From, filter.To, cancellationToken);
    }

    private async Task<List<LookupAsRead>> FoundAsync(ILookupLogFilter filter, int most, CancellationToken cancellationToken)
    {
        var looked = await TokensAsync(filter.Find!, cancellationToken);
        var matching = (await AskedAsync(filter, cancellationToken)).Where(l => l.Tokens.Any(t => looked.Contains(t.Token)));
        var ids = await matching.OrderByDescending(l => l.AskedAtUtc).ThenByDescending(l => l.Id).Select(l => l.Id).ToListAsync(cancellationToken);
        var found = new List<LookupAsRead>();
        foreach (var some in ids.Chunk(AtATime))
        {
            var rows = await NewestFirst(OfAgency().Where(l => some.Contains(l.Id))).ToListAsync(cancellationToken);
            found.AddRange((await ReadAsync(rows, cancellationToken)).Where(r => r.Withheld == LookupWithheld.None));
            if (found.Count > most)
                return found.Take(most + 1).ToList();
        }
        return found;
    }

    /// <summary>
    /// The tokens of the identifier, once the person is within the hourly limit they have for looking up identifiers in the audit log (<see cref="AuditSettings"/>): one count for the two,
    /// since either lets a reader try guesses.
    /// </summary>
    private async Task<List<string>> TokensAsync(LookupLogFind find, CancellationToken cancellationToken)
    {
        if (tokens is null || limiter is null)
            throw new InvalidOperationException("The search by an identifier is not available on this host.");
        var (kind, value, _) = find.Given().Single();
        var looked = await tokens.TokensForAsync(kind, value, cancellationToken);
        if (looked.Count == 0)
            throw new InvalidOperationException("No identifier key can be read, so nothing can be looked up.");
        var limit = (await AuditSettings.ReadAsync(db, _agencyId, cancellationToken)).IdentifierLookupsPerHour;
        if (!limiter.TryTake(_me, looked[0], limit, out var retryAfter))
            throw new AuditLookupLimitExceededException(limit, retryAfter);
        return looked.ToList();
    }

    /// <summary>The rows as this reader may be told of them, in their order.</summary>
    public async Task<IReadOnlyList<LookupAsRead>> ReadAsync(IReadOnlyList<Lookup> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];
        var records = rows.Where(r => r is { RecordType: not null, RecordId: not null }).Select(r => (r.RecordType!, r.RecordId!.Value)).Distinct().ToList();
        var sight = await LookupReasonSight.ForAsync(db, records, ownList, cancellationToken);
        var keptOff = use == LookupLogUse.Copy ? await KeptOffCopiesAsync(records, cancellationToken) : new HashSet<(string, Guid)>();
        // One's own list says what one typed oneself (D32), and needs no judging.
        var names = ownList ? null : _names ??= await LookupProtectedNames.LoadAsync(db, user, tokens, use, cancellationToken);
        var judged = names is null ? null : await names.JudgeAsync(
            db, rows.Select(r => new LookupToJudge(r.Id, r.RecordType, r.RecordId, r.Asked is not null, r.Tokens.Select(t => t.Token).ToList())).ToList(), cancellationToken);

        var read = new List<LookupAsRead>(rows.Count);
        foreach (var row in rows)
        {
            var record = row is { RecordType: { } type, RecordId: { } id } && !keptOff.Contains((type, id)) ? sight.Of(type, id) : null;
            if (row.RecordId is not null && record is null)
            {
                read.Add(new LookupAsRead(row, LookupWithheld.RestrictedRecord, null, null, false, LookupProtectedNames.Judgement.Free));
                continue;
            }
            var protection = judged?[row.Id] ?? LookupProtectedNames.Judgement.Free;
            // What one asked oneself is shown as typed, but on no copy: a paper goes to others.
            var mine = row.AskedByUserId == _me && use != LookupLogUse.Copy;
            var (text, unreadable) = !mine && protection.Hidden ? (null, false) : await OpenAsync(row, cancellationToken);
            read.Add(!mine && (protection.Hidden || names?.Names(text?.Reason) == true)
                ? new LookupAsRead(row, LookupWithheld.ProtectedName, null, null, false, protection)
                : new LookupAsRead(row, LookupWithheld.None, record, text, unreadable, protection));
        }
        return read;
    }

    /// <summary>
    /// Of <paramref name="records"/>, those that no paper or file that leaves the screen names, whoever makes it, as no export of a list does (1.7, 3.3): sealed by a court or a child's,
    /// or of such a report, citation or arrest.
    /// </summary>
    private async Task<IReadOnlySet<(string, Guid)>> KeptOffCopiesAsync(IReadOnlyList<(string Type, Guid Id)> records, CancellationToken cancellationToken)
    {
        var links = await LookupReasonRecords.LinksAsync(db, records, cancellationToken);
        var ids = links.Select(l => l.LinkId).Distinct().ToList();
        var closed = (await SealedMarking.SealedAmongAsync(db, ids, cancellationToken))
            .Concat(await db.RestrictedRecords.AsNoTracking().Where(r => ids.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0)
                .Select(r => r.RecordId).ToListAsync(cancellationToken)).ToHashSet();
        return links.Where(l => closed.Contains(l.LinkId)).Select(l => (l.Type, l.Id)).ToHashSet();
    }

    private async Task<(LookupAskedText? Text, bool Unreadable)> OpenAsync(Lookup row, CancellationToken cancellationToken)
    {
        if (row.Asked is not { } kept)
            return (null, false);
        try
        {
            return (LookupAskedText.From(await protector.RevealAsync(kept, Lookup.ProtectionContext(row.Id), cancellationToken)), false);
        }
        catch (Exception exception) when (exception is FieldProtectionException or JsonException)
        {
            // One row whose key is gone does not close the log: the act stays, and it says so.
            return (null, true);
        }
    }

    public async Task<IReadOnlyList<LookupLogRowDto>> ToDtosAsync(IReadOnlyList<LookupAsRead> read, CancellationToken cancellationToken)
    {
        var names = await NamesAsync(read, cancellationToken);
        return read.Select(r => new LookupLogRowDto(
            r.Row.Id, r.Row.AskedAtUtc, r.Row.AskedByUserId, names(r.Row.AskedByUserId), r.Row.Kind, r.Row.Outcome, r.Row.Refusal, LookupLogWords.Of(r.Row.Outcome, r.Row.Refusal),
            r.Row.HandedOverAtUtc,
            r.Row.Sources.OrderBy(s => s.Position).Select(s => new LookupLogSourceDto(s.Name, s.State, LookupLogWords.Of(s), s.EndedAtUtc, s.ShownAtUtc, s.ArrivedAfterUtc)).ToList(),
            r.Withheld, LookupLogWords.Of(r.Withheld), RecordOf(r), r.Text?.Reason, RunFor(r, names), r.Text is not null, r.Unreadable)).ToList();
    }

    public static LookupLogRecordDto? RecordOf(LookupAsRead read) => read.Record is { } record ? new LookupLogRecordDto(record.Type, record.Id, record.Number, record.IsOpen) : null;

    /// <summary>Whom it was run for; null where nobody is named, or it is withheld.</summary>
    public static string? RunFor(LookupAsRead read, Func<Guid, string> names) =>
        read.Withheld != LookupWithheld.None ? null : read.Row.RunForUserId is { } colleague ? names(colleague) : read.Text?.RunForName;

    public async Task<Func<Guid, string>> NamesAsync(IReadOnlyList<LookupAsRead> read, CancellationToken cancellationToken)
    {
        var known = await users.GetDisplayNamesAsync(read.Select(r => r.Row.AskedByUserId).Concat(read.Select(r => r.Row.RunForUserId).OfType<Guid>()).Distinct(), cancellationToken);
        return id => known.GetValueOrDefault(id, UnknownUser);
    }
}
