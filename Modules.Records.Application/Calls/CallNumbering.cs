using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Calls;

/// <summary>A run of call numbers dispatch's own numbering passes over: the first and last missing, and how many.</summary>
public sealed record CallNumberingBreakDto(string FirstMissing, string LastMissing, long Missing);

/// <summary>The breaks found over the days asked about, at most <see cref="CallNumbering.MaxBreaks"/>; <paramref name="More"/> when there are others.</summary>
public sealed record CallNumberingBreaksDto(IReadOnlyList<CallNumberingBreakDto> Breaks, bool More);

/// <summary>
/// The breaks in the numbering of the calls a connection sent for some days of the agency's calendar (roadmap 1G.0,
/// "Reconciliation": a call that never arrived). It answers only the numbers missing, never a call's nor how many are held. A
/// call its reader may not see is not reported missing, because it is not: someone who compares the list with the breaks can
/// work out that such a number exists, and nothing else of it. So each check is recorded. A message held for a person, one
/// skipped, a dispatch center that numbers several agencies in one series, and a call deleted after the agency's period for calls
/// each leave a break that is not a call lost.
/// </summary>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.Admin)]
public sealed record GetCallNumberingBreaksQuery(Guid ConnectionId, DateOnly From, DateOnly To) : IRequest<CallNumberingBreaksDto>;

public sealed class GetCallNumberingBreaksValidator : AbstractValidator<GetCallNumberingBreaksQuery>
{
    /// <summary>The most days one check covers: a busy center's month is tens of thousands of numbers.</summary>
    public const int MaxDays = 31;

    public GetCallNumberingBreaksValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.From).Must(d => d.Year is >= 1900 and <= 9000).WithMessage("Choose a date from 1900 on.");
        RuleFor(x => x.To).Must((x, to) => to >= x.From && to.DayNumber - x.From.DayNumber < MaxDays && to.Year <= 9000)
            .WithMessage($"Choose from 1 to {MaxDays} days, the last on or after the first.");
    }
}

public sealed class GetCallNumberingBreaksHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetCallNumberingBreaksQuery, CallNumberingBreaksDto>
{
    public async Task<CallNumberingBreaksDto> Handle(GetCallNumberingBreaksQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var zone = await CallDays.ZoneAsync(db, agencyId, cancellationToken);
        var (start, end) = (CallDays.StartUtc(request.From, zone), CallDays.StartUtc(request.To.AddDays(1), zone));
        // Read to decide, whoever may see each call: only numbers that belong to no call held leave this method.
        var numbers = await db.CallsForService.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.ConnectionId == connection.Id && c.CallReceivedUtc >= start && c.CallReceivedUtc < end)
            .Select(c => c.CallNumber)
            .ToListAsync(cancellationToken);
        var breaks = CallNumbering.Breaks(numbers);
        return new CallNumberingBreaksDto(breaks.Take(CallNumbering.MaxBreaks).ToList(), breaks.Count > CallNumbering.MaxBreaks);
    }
}

/// <summary>Finds breaks in a source's own numbering: numbers with the same text before their last run of digits count as one series.</summary>
public static class CallNumbering
{
    public const int MaxBreaks = 100;

    /// <summary>The breaks between the lowest and highest number of each series, in order. A number that ends in no digits is in no series.</summary>
    public static IReadOnlyList<CallNumberingBreakDto> Breaks(IEnumerable<string> callNumbers)
    {
        var breaks = new List<CallNumberingBreakDto>();
        foreach (var series in callNumbers.Select(Parse).Where(n => n is not null).Select(n => n!.Value)
                     .GroupBy(n => n.Prefix, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            (long Number, int Width)? before = null;
            foreach (var (_, number, width) in series.DistinctBy(n => n.Number).OrderBy(n => n.Number))
            {
                if (before is { } last && number - last.Number > 1)
                {
                    string Written(long missing) => series.Key + missing.ToString(CultureInfo.InvariantCulture).PadLeft(last.Width, '0');
                    breaks.Add(new CallNumberingBreakDto(Written(last.Number + 1), Written(number - 1), number - last.Number - 1));
                }
                before = (number, width);
            }
        }
        return breaks;
    }

    private static (string Prefix, long Number, int Width)? Parse(string callNumber)
    {
        var text = callNumber.Trim();
        var digits = text.Length;
        while (digits > 0 && char.IsAsciiDigit(text[digits - 1]))
            digits--;
        var width = text.Length - digits;
        // More digits than a long holds is no counter.
        return width is > 0 and <= 18
            ? (text[..digits], long.Parse(text.AsSpan(digits), NumberStyles.None, CultureInfo.InvariantCulture), width)
            : null;
    }
}
