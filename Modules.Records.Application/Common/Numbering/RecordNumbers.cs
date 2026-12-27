using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;

namespace Modules.Records.Application.Common.Numbering;

/// <summary>
/// The agency numbers of incidents, arrests and citations (roadmap 3.10, <c>Documents/specs/3.10-record-numbers.md</c>): the one place that takes an automatic
/// number, or asks whether a typed one is in use. The list it reads is kept by the save pipeline, and the database has the last word: a number
/// taken between the question and the save is refused there (<see cref="RecordNumberTaken"/>).
/// </summary>
public static class RecordNumbers
{
    /// <summary>How many numbers are looked up at once: a few, and more each time all of them are in use, for an agency that brought its old reports in.</summary>
    private const int FirstLook = 10;
    private const int LongestLook = 1000;

    /// <summary>
    /// The next automatic number of a record of <paramref name="recordType"/>, written as the agency's format says and with the agency's own date, past every number
    /// in use. Taken in a save of its own (<see cref="AgencySequences.TakeAsync"/>), so call it before making any other change on the context.
    /// </summary>
    public static async Task<string> TakeNextAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, string recordType, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var key = FormatKey(recordType);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var format = settings.Effective(key)!;
        var today = AgencyTimeZone.ToAgencyTime(nowUtc, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)));
        string Written(long number) => IncidentNumFormatter.Format(format, today.Year, today.Month, today.Day, number);
        // A format from before the settings page checked them (roadmap 1.26) can lack its sequence, and would number every record alike.
        if (Written(1) == Written(2))
            throw new InvalidOperationException(
                $"The agency's number format \"{format}\" has no sequence, so it can't number records. An administrator adds a run of x to it in Settings, for example yyyy-xxxxxx.");

        var taken = await AgencySequences.TakeAsync(db, jurisdictionId, agencyId, key, today.Year, NextFreeAsync, cancellationToken);
        return Written(taken);

        async Task<long> NextFreeAsync(long last)
        {
            for (var look = FirstLook; ; look = Math.Min(look * 10, LongestLook))
            {
                var numbers = Enumerable.Range(1, look).Select(i => (Sequence: last + i, Key: RecordNumberKey.Of(Written(last + i))!)).ToList();
                var keys = numbers.Select(n => n.Key).ToList();
                var inUse = (await Listed(db, jurisdictionId, agencyId, recordType).Where(n => keys.Contains(n.Number)).Select(n => n.Number)
                    .ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
                foreach (var (sequence, number) in numbers)
                    if (!inUse.Contains(number))
                        return sequence;
                last += look;
            }
        }
    }

    /// <summary>
    /// Whether another record of the type has the number, deleted ones and those the user may not open included. The answer says that it is in use and
    /// never by which record.
    /// </summary>
    /// <param name="exceptRecordId">The record that is to have it, or null for a new one.</param>
    public static async Task<bool> TakenAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, string recordType, string? number, Guid? exceptRecordId, CancellationToken cancellationToken) =>
        RecordNumberKey.Of(number) is { } key
        && await Listed(db, jurisdictionId, agencyId, recordType).AnyAsync(n => n.Number == key && n.RecordId != exceptRecordId, cancellationToken);

    /// <summary>
    /// Refuses a typed number that is in use, or that only looks like another one (<see cref="RecordNumberKey.IsPlain"/>), at the field it was typed in. Nothing is asked when the record already has it, so one that has shared its number since
    /// before the list was made can still be saved.
    /// </summary>
    /// <param name="stored">The number the record has now; null for a new one.</param>
    /// <param name="property">The request's property that holds the number, as its validator names it.</param>
    public static async Task EnsureFreeAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, string recordType, string? number, string? stored, Guid? recordId, string property,
        CancellationToken cancellationToken)
    {
        if (RecordNumberKey.Of(number) == RecordNumberKey.Of(stored))
            return;
        if (!RecordNumberKey.IsPlain(number))
            throw new ValidationException([new ValidationFailure(property,
                "The number has a character that can't be in a number, such as one that doesn't show. Type it again instead of pasting it.")]);
        if (!await TakenAsync(db, jurisdictionId, agencyId, recordType, number, recordId, cancellationToken))
            return;
        throw new ValidationException([new ValidationFailure(property, RecordNumberTaken.Sentence(recordType, number!.Trim()))]);
    }

    private static IQueryable<Domain.Entities.RecordNumberInUse> Listed(IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, string recordType) =>
        // The agency is named, not the one in use: a draft made from a call has no signed-in user.
        db.RecordNumbersInUse.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && n.AgencyId == agencyId && n.RecordType == recordType);

    private static string FormatKey(string recordType) => recordType switch
    {
        InvolvementOwnerTypes.Incident => ConfigurationKeys.IncidentFormat,
        InvolvementOwnerTypes.Arrest => ConfigurationKeys.ArrestFormat,
        InvolvementOwnerTypes.Citation => ConfigurationKeys.CitationFormat,
        _ => throw new ArgumentException($"'{recordType}' has no agency number.", nameof(recordType)),
    };
}
