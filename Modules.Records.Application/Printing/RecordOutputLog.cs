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
        if (tenant.GetAgencyId() == Guid.Empty)
            throw new UnauthorizedAccessException("Printing and exporting records needs an agency.");
        var now = _clock.GetUtcNow().UtcDateTime;
        var (year, number) = await AgencyNumbers.ReserveAsync(db, tenant, timeZones, RecordOutputs.SequenceKey, now, cancellationToken);
        return new Reservation(tenant.GetJurisdictionId(), tenant.GetAgencyId(), tenant.GetUserId(), year, number, now);
    }

    /// <summary>
    /// Adds a public release copy to the log (roadmap 1.19); the caller saves it with the copy and its file. Inside a
    /// request it is <c>Prepared</c> until its audit row confirms it.
    /// </summary>
    public RecordOutput AddRelease(
        Reservation r, string subjectRecordType, Guid subjectId, long? subjectRecordNumber, IReadOnlyCollection<string> sections,
        string requestNumber, int included, int withheld)
    {
        var scope = AuditScope.Current;
        var output = RecordOutput.Release(r.JurisdictionId, r.AgencyId, r.Year, r.Number, subjectRecordType, subjectId,
            subjectRecordNumber, sections, requestNumber, included, withheld, r.UserId, r.AtUtc, prepared: scope is not null);
        db.RecordOutputs.Add(output);
        scope?.ConfirmOutput(output.Id);
        return output;
    }

    /// <summary>
    /// Adds a media blotter or a public statistics table issued for the public (roadmap 1.21, D40); the caller saves it with the
    /// issued output and its file. Inside a request it is <c>Prepared</c> until its audit row confirms it.
    /// </summary>
    public RecordOutput AddPublicRelease(Reservation r, string outputType, string description, int rowCount)
    {
        var scope = AuditScope.Current;
        var output = RecordOutput.PublicRelease(r.JurisdictionId, r.AgencyId, r.Year, r.Number, outputType, description, rowCount,
            r.UserId, r.AtUtc, prepared: scope is not null);
        db.RecordOutputs.Add(output);
        scope?.ConfirmOutput(output.Id);
        return output;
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
    /// Adds one print of several records to the log (roadmap 1.11, D20 and D7: labels, a hand-off's receipt), naming each it covers;
    /// the caller saves. Inside a request it is <c>Prepared</c> until its audit row confirms it.
    /// </summary>
    public RecordOutput AddPrintOfSeveral(
        Reservation r, string outputType, string format, string subjectRecordType, IReadOnlyCollection<Guid> subjectIds,
        IReadOnlyCollection<(string RecordType, Guid RecordId)> covers)
    {
        var scope = AuditScope.Current;
        var output = RecordOutput.PrintOfSeveral(r.JurisdictionId, r.AgencyId, r.Year, r.Number, outputType, format,
            subjectRecordType, subjectIds, covers, r.UserId, r.AtUtc, prepared: scope is not null);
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

    /// <summary>
    /// Adds a file kept on a record that is being handed out as it was stored (roadmap 1.8, D23): an export of the record the
    /// file is on; the caller saves, and hands the file over only once its audit row confirms it. Inside a request it is
    /// <c>Prepared</c> until then.
    /// </summary>
    public RecordOutput AddDownload(Reservation r, string subjectRecordType, Guid subjectId, long? subjectRecordNumber, string description)
    {
        var scope = AuditScope.Current;
        var output = RecordOutput.Download(r.JurisdictionId, r.AgencyId, r.Year, r.Number, subjectRecordType, subjectId,
            subjectRecordNumber, description, r.UserId, r.AtUtc, prepared: scope is not null);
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
