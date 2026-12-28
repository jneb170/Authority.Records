using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Reports.Running;

/// <summary>
/// Everything one run reads with: the reader's access and permissions, the agency's report settings, the period and its
/// comparisons, the filters resolved (units with the units beneath them, areas in their stored form), and the time of
/// the run. Made once per request by <see cref="CreateAsync"/>, which also refuses until the agency's facts are built
/// (D34) and sets the reads' timeout.
/// </summary>
internal sealed class ReportRunContext
{
    public required IApplicationDbContext Db { get; init; }
    public required RecordAccess Access { get; init; }
    public required ICurrentUserContext User { get; init; }
    public required IAgencyModules Modules { get; init; }

    /// <summary>Names the investigators a case report's rows name (by name only, in the jurisdiction).</summary>
    public required IUserLookupService Users { get; init; }
    public required Guid JurisdictionId { get; init; }
    public required Guid AgencyId { get; init; }
    public required ReportSettings Settings { get; init; }
    public required ReportParameters Parameters { get; init; }
    public required ReportPeriod Period { get; init; }
    public required DateTime AsOfUtc { get; init; }
    public required ReportFactsStatus Readiness { get; init; }

    /// <summary>The owning units asked for, each with the units beneath it; null for every unit.</summary>
    public IReadOnlySet<Guid>? Units { get; init; }

    /// <summary>The areas asked for, normalised as the fact rows store them (D6); empty for every area.</summary>
    public IReadOnlyList<string> Areas { get; init; } = [];

    /// <summary>The layer <see cref="Areas"/> are codes of (1.12, D24); null where they are ZIP codes and cities.</summary>
    public Guid? AreaLayerId => Parameters.AreaLayerId;

    /// <summary>The codes asked for, upper-cased; empty for every code.</summary>
    public IReadOnlyList<string> Codes { get; init; } = [];

    public bool Has(string permission) => User.HasPermission(permission);

    /// <summary>Refuses the run, naming <paramref name="permission"/>, unless the reader holds it.</summary>
    public void Require(string permission)
    {
        if (!Has(permission))
            throw ReportRefusal.Needs(Modules, AgencyId, permission);
    }

    /// <summary>Refuses the run when a record type it reads is not readable, naming the permission (D11).</summary>
    public void Require(bool readable, string permission)
    {
        if (!readable)
            throw ReportRefusal.Needs(Modules, AgencyId, permission, heldNarrower: RestrictedHeldNarrower(User, permission));
    }

    /// <summary>
    /// True when <paramref name="permission"/> is a restricted-access permission the reader holds, but for some units only
    /// (roadmap 1.3, PR 5, second part): a report's juvenile parts need it agency-wide, and the refusal says so.
    /// </summary>
    public static bool RestrictedHeldNarrower(ICurrentUserContext user, string permission)
        => permission is Permissions.RestrictedJuvenile or Permissions.RestrictedSensitive or Permissions.RestrictedInternal
           && user.HasPermission(permission);

    public static async Task<ReportRunContext> CreateAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        ICurrentUserContext user,
        IAgencyModules modules,
        IUserLookupService users,
        ReportParameters parameters,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var readiness = await ReportFactsReadiness.EnsureReadableAsync(db, agencyId, cancellationToken);
        db.SetCommandTimeout(TimeSpan.FromSeconds(ReportLimits.TimeoutSeconds));
        var settings = await ReportSettings.ReadAsync(db, agencyId, cancellationToken);
        var today = settings.Today(nowUtc);

        return new ReportRunContext
        {
            Db = db,
            Access = db.Access,
            User = user,
            Modules = modules,
            Users = users,
            JurisdictionId = tenant.GetJurisdictionId(),
            AgencyId = agencyId,
            Settings = settings,
            Parameters = parameters,
            Period = ReportPeriod.Resolve(parameters, today),
            AsOfUtc = nowUtc,
            Readiness = readiness,
            Units = await UnitsAsync(db, agencyId, parameters.OwningUnitIds, "Parameters." + nameof(ReportParameters.OwningUnitIds), cancellationToken),
            Areas = parameters.Areas
                .SelectMany(a => parameters.AreaLayerId is null ? new[] { AreaKeys.Zip(a), AreaKeys.City(a) } : [AreaKeys.Code(a)])
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .ToList(),
            Codes = parameters.Codes.Select(c => c.Trim().ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>
    /// The units asked for and every unit beneath them (by the units' paths), in the agency. A unit that is not the
    /// agency's is refused as a validation error, rather than counted as nothing.
    /// </summary>
    internal static async Task<IReadOnlySet<Guid>?> UnitsAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyList<Guid> asked, string property, CancellationToken cancellationToken)
    {
        if (asked.Count == 0)
            return null;
        var units = await db.OrgUnits.AsNoTracking()
            .Where(u => u.AgencyId == agencyId)
            .Select(u => new { u.Id, u.Path })
            .ToListAsync(cancellationToken);
        var chosen = units.Where(u => asked.Contains(u.Id)).ToList();
        if (chosen.Count != asked.Distinct().Count())
            throw new FluentValidation.ValidationException(
                [new FluentValidation.Results.ValidationFailure(property, "Choose units of your agency.")]);
        return units.Where(u => chosen.Any(c => u.Path.StartsWith(c.Path, StringComparison.Ordinal))).Select(u => u.Id).ToHashSet();
    }
}
