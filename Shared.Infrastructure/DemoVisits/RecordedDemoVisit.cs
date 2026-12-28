namespace Shared.Infrastructure.DemoVisits;

/// <summary>
/// One visit to the public demo (roadmap 0.1): when, in which roles, from which address and roughly where that is. Kept with the
/// accounts, not the records, so that a reset of the demo's data leaves it, and for <see cref="KeptFor"/>. Nothing here says what the
/// visitor opened.
/// </summary>
/// <remarks>
/// Written by <see cref="DemoVisitLog"/> when somebody comes in by the demo button, and only there: a server that offers no demo records
/// none, and one that offered it once keeps those for their year. Never an account change (<see cref="Identity.AccountChangeReader"/> skips it): the audit trail is read inside the demo's own
/// agency, and an address must not reach it by this way.
/// </remarks>
public sealed class RecordedDemoVisit
{
    /// <summary>The owner's choice, 27 December 2026 (<c>Documents/rulings/0.1.md</c>).</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(365);

    public const int RolesMaxLength = 200;

    /// <summary>As the audit trail's client address.</summary>
    public const int AddressMaxLength = 64;

    /// <summary>The longest city, region or country kept.</summary>
    public const int PlaceMaxLength = 100;

    public Guid Id { get; set; } = Guid.NewGuid();

    public DateTime StartedUtc { get; set; }

    /// <summary>The latest activity of the visit's session, copied from it (<see cref="DemoVisitUpkeep"/>) because the session goes first.</summary>
    public DateTime LastActiveUtc { get; set; }

    /// <summary>The session the visitor is in now (<see cref="Identity.UserSession"/>): another one after a change of role. No foreign key: the visit outlives it.</summary>
    public string SessionId { get; set; } = string.Empty;

    /// <summary>The roles taken, by name, in the order they were taken.</summary>
    public string Roles { get; set; } = string.Empty;

    public string? Address { get; set; }

    public string? City { get; set; }
    public string? Region { get; set; }
    public string? Country { get; set; }

    /// <summary>When the address was looked up, whether or not a place was found; null until then.</summary>
    public DateTime? PlaceCheckedUtc { get; set; }

    /// <summary>One of this project's own checks of the site, which come in by the same button.</summary>
    public bool Automatic { get; set; }
}
