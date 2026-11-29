namespace Modules.Records.Application.Common;

/// <summary>
/// Marks a request the public demo's accounts may never send, whatever role they hold: the demo rate limit behavior
/// refuses it with <see cref="Exceptions.DemoLimitExceededException"/> before anything else looks at it. Used for
/// requests that would put a visitor's own data on the demo host (a legacy import's files, roadmap 3.2).
/// </summary>
public interface IRefusedForDemoAccounts
{
    /// <summary>What the visitor is told.</summary>
    string DemoRefusal { get; }
}
