using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Writes one <see cref="AuthenticationActions.SignInThrottled"/> row for each address and minute in which
/// <see cref="SignInThrottle"/> refused tries, with how many (roadmap 1.5 PR 7a, D17; CJIS AU-2 c (1)): a flood is one row a minute,
/// not one a try. Written once the minute is over, and as the host stops. No account is named, because a refused try's was never
/// looked up, so the row is in no agency's trail (<c>access:system</c>, 1.4 D19); the tries counted before it each have their own row.
/// </summary>
/// <remarks>
/// Registered in the one host that serves sign-in. The refusal has been answered long before: a row that cannot be written is
/// logged as an error and nothing else changes, as with any refused sign-in's.
/// </remarks>
public sealed class SignInThrottleRecorder(
    IServiceScopeFactory scopes, SignInThrottle throttle, TimeProvider time, ILogger<SignInThrottleRecorder> logger) : BackgroundService
{
    /// <summary>How often the minutes that are over are looked for.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(15);

    /// <summary>Set as the host stops, for every row not written yet: those of a pass under way too.</summary>
    private readonly CancellationTokenSource _giveUp = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(Every, time, stoppingToken);
                await WriteAsync();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// What is still counted goes in the trail before the host is gone, all of it within the time one row may take: a trail that
    /// does not answer must not hold the stop up.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _giveUp.CancelAfter(AuditWriteLimits.WriteTimeout);
        using var sooner = cancellationToken.Register(_giveUp.Cancel);
        await base.StopAsync(cancellationToken);
        await WriteAsync(all: true);
    }

    public override void Dispose()
    {
        _giveUp.Dispose();
        base.Dispose();
    }

    /// <summary>
    /// Writes the rows of the minutes that are over, or of every one when <paramref name="all"/>. One that cannot be written, or
    /// not in time as the host stops, is logged.
    /// </summary>
    public async Task WriteAsync(bool all = false)
    {
        foreach (var refusals in throttle.TakeRefusals(all))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_giveUp.Token);
                timeout.CancelAfter(AuditWriteLimits.WriteTimeout);
                await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(Row(refusals), timeout.Token);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "The audit row for {Count} refused sign-in tries from {Address} could not be written.",
                    refusals.Count, refusals.Address);
            }
        }
    }

    private static AuditAccessEntry Row(SignInRefusals refusals) => new()
    {
        Category = AuditCategories.Authentication,
        ActionType = AuthenticationActions.SignInThrottled,
        EventType = refusals.Kind.ToString(),
        Outcome = AuditOutcomes.Denied,
        Severity = "Warning",
        OccurredOnUtc = refusals.FirstUtc,
        Source = refusals.Source,
        ClientAddress = refusals.Address,
        Message = $"{refusals.Count} {(refusals.Count == 1 ? "try" : "tries")} to "
            + (refusals.Kind == SignInTryKind.SignIn ? "sign in" : "unlock a session or confirm a password")
            + " refused within a minute: "
            + (refusals.TooManyWrong ? "too many wrong passwords or codes had come from this address." : "too many from this address were being checked at the same moment.")
            + " Nothing in them was checked.",
        Payload = JsonSerializer.Serialize(new { refused = refusals.Count }),
    };
}
