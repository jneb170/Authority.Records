using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Areas;

/// <summary>
/// A pass over an agency's reports that gave many of them their areas of one layer (roadmap 1.12): the first, once the layer has boundaries
/// in force (D21), or a re-derive an administrator asked for (D22). Never deleted: its row in the audit log is what says why a report's area is
/// not the one it was.
/// </summary>
public sealed class AreaStampRun : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int ReasonMaxLength = 500;
    public const string RangeCode = "area.rederive-range";
    public const string ReasonCode = "area.rederive-reason";

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid LayerId { get; private set; }

    /// <summary>The first pass over the layer; false for a re-derive.</summary>
    public bool IsFirst { get; private set; }

    /// <summary>The first and the last day whose reports a re-derive goes over; null on the first pass, which goes over them all.</summary>
    public DateOnly? FromDate { get; private set; }

    /// <inheritdoc cref="FromDate"/>
    public DateOnly? ToDate { get; private set; }

    public Guid? RequestedByUserId { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }

    /// <summary>Null while a re-derive waits or is under way.</summary>
    public DateTime? CompletedAtUtc { get; private set; }

    /// <summary>
    /// How many reports it went over on the first pass, and changed on a re-derive. Of all the agency's, so no event says it: beside how many
    /// of them somebody can see, it would tell how many are kept from them.
    /// </summary>
    public int? Reports { get; private set; }

    private AreaStampRun() { } // EF

    private AreaStampRun(AreaLayer layer, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(layer);
        (Id, JurisdictionId, AgencyId, LayerId, RequestedAtUtc) = (Guid.NewGuid(), layer.JurisdictionId, layer.AgencyId, layer.Id, nowUtc);
    }

    /// <summary>The first pass over the layer, once it is done.</summary>
    /// <param name="reports">How many reports it went over.</param>
    public static AreaStampRun First(AreaLayer layer, int reports, DateTime startedAtUtc, DateTime nowUtc)
    {
        var run = new AreaStampRun(layer, startedAtUtc) { IsFirst = true, Reports = reports, CompletedAtUtc = nowUtc };
        run.AddDomainEvent(new ReportsFirstStampedDomainEvent(run.Id, layer.Id, layer.AgencyId, layer.Name));
        return run;
    }

    /// <summary>A re-derive, to be carried out (<see cref="Complete"/>).</summary>
    /// <param name="reason">
    /// Typed, and kept by the event alone, which the audit log does: here it would be a text that nobody is shown, and that a court order about a
    /// report it speaks of does not come upon.
    /// </param>
    public static AreaStampRun Rederive(AreaLayer layer, DateOnly from, DateOnly to, string? reason, Guid userId, DateTime nowUtc)
    {
        if (to < from)
            throw new DomainException(RangeCode, "The last day cannot be before the first.");
        var typed = reason?.Trim();
        if (string.IsNullOrEmpty(typed) || typed.Length > ReasonMaxLength)
            throw new DomainException(ReasonCode, $"Say why the areas are worked out again, in at most {ReasonMaxLength} characters.");

        var run = new AreaStampRun(layer, nowUtc) { FromDate = from, ToDate = to, RequestedByUserId = userId };
        run.AddDomainEvent(new ReportAreasRederiveRequestedDomainEvent(run.Id, layer.Id, layer.AgencyId, layer.Name, from, to, typed));
        return run;
    }

    /// <summary>Carried out; <paramref name="changed"/> reports are in another area, or in the same one by other boundaries.</summary>
    public void Complete(int changed, DateTime nowUtc) => (Reports, CompletedAtUtc) = (changed, nowUtc);
}
