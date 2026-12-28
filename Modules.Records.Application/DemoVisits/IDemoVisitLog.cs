namespace Modules.Records.Application.DemoVisits;

/// <summary>Who has tried the public demo (roadmap 0.1), as kept with the accounts, so that a reset of the demo's records leaves it.</summary>
public interface IDemoVisitLog
{
    /// <summary>
    /// One page of the visits, the newest first, with how many there are. <paramref name="automatic"/>: this project's own checks of the
    /// site instead of its visitors.
    /// </summary>
    Task<DemoVisitsDto> ReadAsync(bool automatic, int pageNumber, int pageSize, CancellationToken cancellationToken = default);
}
