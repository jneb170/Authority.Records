namespace Modules.Records.Application.Abstractions;

/// <summary>Identity role names used for authorization checks in the application layer.</summary>
public static class RoleNames
{
    public const string Super = "Super";
    public const string Admin = "Admin";
    public const string Supervisor = "Supervisor";
    public const string Officer = "Officer";
    public const string Dispatcher = "Dispatcher";

    /// <summary>Records unit staff: index maintenance, state reporting, records release.</summary>
    public const string Records = "Records";

    /// <summary>Every role, in the order they are seeded and listed in the admin UI.</summary>
    public static readonly IReadOnlyList<string> All = [Super, Admin, Supervisor, Officer, Dispatcher, Records];
}
