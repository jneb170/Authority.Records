using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Printing;

/// <summary>
/// Writes the output log (1.7): reserves the next output number for the caller's agency and adds the
/// <see cref="RecordOutput"/> row, which the caller saves together with whatever it is handing out. Used by every
/// print and export command, so every one is numbered and audited the same way. Not registered in DI: a handler
/// builds one over its own context (<c>AppDbContext</c> is transient, so an injected log would add the row to a
/// context nobody saves).
/// </summary>
/// <remarks>
/// For the Audit track (1.4): this generalises the filing packet's <see cref="CaseFilingExport"/>. The row's
/// <c>RecordOutputRecordedDomainEvent</c> becomes the audit entry inside <c>AppDbContext.SaveChangesAsync</c>, as
/// every domain event does; there is no handler.
/// </remarks>
public sealed class RecordOutputLog(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private const int MaxRetries = 5;

    /// <summary>The output being recorded: its number and the moment, in UTC and in the agency's zone.</summary>
    public sealed record Reservation(Guid JurisdictionId, Guid AgencyId, Guid UserId, int Year, long Number, DateTime AtUtc)
    {
        public string DisplayNumber => RecordOutputs.FormatNumber(Year, Number);
    }

    /// <summary>
    /// Reserves the next number in its own save, as record numbers are (a number skipped by a later failure is
    /// harmless; a number used twice is not). The year is the agency's, not UTC's, so a print on 31 December at
    /// 7 p.m. in Texas is numbered in that year. Call it before making any other change on the context: its save
    /// commits whatever the context already tracks.
    /// </summary>
    public async Task<Reservation> ReserveAsync(CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new UnauthorizedAccessException("Printing and exporting records needs an agency.");

        var now = _clock.GetUtcNow().UtcDateTime;
        var year = TimeZoneInfo.ConvertTimeFromUtc(now, timeZones.GetTimeZone(agencyId)).Year;

        AgencySequenceCounter? counter = null;
        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            var isNew = false;
            counter ??= await db.AgencySequenceCounters.FirstOrDefaultAsync(c =>
                c.JurisdictionId == jurisdictionId &&
                c.AgencyId == agencyId &&
                c.CounterKey == RecordOutputs.SequenceKey &&
                c.Year == year, cancellationToken);

            if (counter is null)
            {
                counter = new AgencySequenceCounter(jurisdictionId, agencyId, RecordOutputs.SequenceKey, year);
                db.AgencySequenceCounters.Add(counter);
                isNew = true;
            }

            var number = counter.Increment();
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new Reservation(jurisdictionId, agencyId, tenant.GetUserId(), year, number, now);
            }
            catch (DbUpdateConcurrencyException ex) when (!isNew)
            {
                await ex.Entries.Single().ReloadAsync(cancellationToken);
            }
            catch (DbUpdateException) when (isNew)
            {
                db.Detach(counter);
                counter = null;
            }
        }

        throw new InvalidOperationException("Could not number the output after several attempts. Please try again.");
    }

    /// <summary>Adds a print to the log; the caller saves. Inside a request it is <c>Prepared</c> until its audit row confirms it.</summary>
    public RecordOutput AddPrint(
        Reservation r, string outputType, string format, string subjectRecordType, Guid subjectId,
        long? subjectRecordNumber, IReadOnlyCollection<string> sections, string? recipient)
    {
        var scope = AuditScope.Current;
        var output = RecordOutput.Print(r.JurisdictionId, r.AgencyId, r.Year, r.Number, outputType, format,
            subjectRecordType, subjectId, subjectRecordNumber, sections, recipient, r.UserId, r.AtUtc, prepared: scope is not null);
        db.RecordOutputs.Add(output);
        scope?.ConfirmOutput(output.Id);
        return output;
    }

    /// <summary>
    /// Adds an export that is being handed out; the caller saves. Inside a request it is <c>Prepared</c> until its audit
    /// row confirms it.
    /// </summary>
    public RecordOutput AddExport(Reservation r, string outputType, string format, string filterDescription, int rowCount, int withheldCount)
    {
        var scope = AuditScope.Current;
        var output = RecordOutput.Export(r.JurisdictionId, r.AgencyId, r.Year, r.Number, outputType, format,
            filterDescription, rowCount, withheldCount, r.UserId, r.AtUtc, prepared: scope is not null);
        db.RecordOutputs.Add(output);
        scope?.ConfirmOutput(output.Id);
        return output;
    }

    /// <summary>Adds an export that was refused; the caller saves, then refuses.</summary>
    public RecordOutput AddRefusedExport(Reservation r, string outputType, string format, string filterDescription, int matchedCount)
    {
        var output = RecordOutput.RefusedExport(r.JurisdictionId, r.AgencyId, r.Year, r.Number, outputType, format,
            filterDescription, matchedCount, r.UserId, r.AtUtc);
        db.RecordOutputs.Add(output);
        // Its change row records the refusal itself: the request's access row must not say a change was saved.
        AuditScope.Current?.MarkOwnRefusalRecorded();
        return output;
    }
}
