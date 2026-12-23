using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Sending;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>What a connection that calls out needs before it sends (roadmap 1G.0 PR 13), for the tests that are about something else.</summary>
internal static class SendingSetUp
{
    /// <summary>A random text of the length a jail would give.</summary>
    public const string AgreedSecret = "kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0cA";

    public static void Approve(this InterfaceHostOptions host, Guid connectionId, string url = "https://jail.example.test/arrests", params string[] networks) =>
        host.ApprovedAddresses[connectionId.ToString()] = new InterfaceApprovedAddressOptions { Url = url, Networks = [.. networks], AnyPublicAddress = networks.Length == 0 };

    /// <summary>Stores the secret as the command does, whoever is signed in.</summary>
    public static async Task StoreSecretAsync(AppDbContext db, IFieldProtector protector, Guid connectionId, Guid byUserId, DateTime atUtc)
    {
        var connection = await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == connectionId);
        db.InterfaceSigningSecrets.Add(connection.StoreSigningSecret(
            null, await InterfaceSending.ProtectAsync(protector, connectionId, AgreedSecret, CancellationToken.None), 365, byUserId, atUtc));
        await db.SaveChangesAsync();
    }
}

/// <summary>The host's switches as they are at each question.</summary>
internal sealed class FixedMonitor(InterfaceHostOptions value) : IOptionsMonitor<InterfaceHostOptions>
{
    public InterfaceHostOptions CurrentValue => value;
    public InterfaceHostOptions Get(string? name) => value;
    public IDisposable? OnChange(Action<InterfaceHostOptions, string?> listener) => null;
}
