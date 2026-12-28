using Microsoft.Extensions.Options;
using Modules.Records.Application.Interfaces.Systems;
using Shared.Infrastructure.Interfaces.Keys;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>What one connection may hand in over a day (roadmap 1G.0 PR 11): by what is kept of it, its rows included.</summary>
public sealed class InterfaceMessageVolumeTests
{
    private static InterfaceMessageVolume Volume(int megabytes) => new(Options.Create(new InterfaceSystemsOptions { MegabytesPerDay = megabytes }));

    [Fact]
    public void Very_many_very_small_messages_are_bounded_too_and_each_connection_has_its_own()
    {
        using var volume = Volume(2);
        var connection = Guid.NewGuid();
        var taken = 0;
        while (volume.TryTake(connection, 1, out _))
            Assert.True(++taken <= 1024, "More were let in than their rows leave room for.");

        Assert.InRange(taken, 600, 1024); // 2 MB in messages of a byte, each with 2 KB of rows
        Assert.False(volume.TryTake(connection, 1, out var retryAfter));
        Assert.InRange(retryAfter.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5));
        Assert.True(volume.TryTake(Guid.NewGuid(), 1, out _));
    }

    /// <summary>However small the host sets it: a limit no message fits in would answer an error, not a refusal.</summary>
    [Fact]
    public void The_largest_message_fits_in_the_smallest_day()
    {
        using var volume = Volume(0);
        var connection = Guid.NewGuid();
        Assert.True(volume.TryTake(connection, ReceiveInterfaceMessageCommand.MaxContentBytes, out _));
        Assert.False(volume.TryTake(connection, ReceiveInterfaceMessageCommand.MaxContentBytes, out _));
    }
}
