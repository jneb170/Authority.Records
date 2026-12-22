using MediatR;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Services;

/// <summary>
/// The shortcuts of the classic pages (roadmap 5.3; 3.11 PR 9a): the ones in use for the signed-in person, each for its own
/// action, read once, and the product's where they cannot be read.
/// </summary>
public sealed class HotkeyConfigServiceTests
{
    [Fact]
    public async Task Each_action_has_the_keys_in_use_for_the_person()
    {
        var sender = new FakeSender(() => new MySettingsDto(true,
        [
            Setting(ConfigurationKeys.HotkeyRelease, "Alt+4"),
            Setting(ConfigurationKeys.Theme, "dark"),
            Setting(ConfigurationKeys.HotkeySave, "Alt+3"),
            Setting(ConfigurationKeys.HotkeyModify, "Alt+2"),
            Setting(ConfigurationKeys.HotkeyNew, "Alt+1"),
        ]));
        var service = new HotkeyConfigService(sender);

        Assert.Equal(new HotkeyBindings(New: "Alt+1", Modify: "Alt+2", Save: "Alt+3", Release: "Alt+4"), await service.GetBindingsAsync());
        await service.GetBindingsAsync();
        Assert.Equal(1, sender.Reads);
    }

    [Fact]
    public async Task Where_they_cannot_be_read_the_pages_have_the_products()
    {
        var service = new HotkeyConfigService(new FakeSender(() => throw new InvalidOperationException("No database.")));

        Assert.Equal(HotkeyBindings.Default, await service.GetBindingsAsync());
    }

    /// <summary>In use, and not what the person chose or would have otherwise.</summary>
    private static MySettingDto Setting(string key, string value) =>
        new(key, value, SettingSource.User, LockedBy: null, OwnValue: "Alt+8", InheritedValue: "Alt+9", SettingSource.Default, KeysTakenBy: null);

    private sealed class FakeSender(Func<MySettingsDto> answer) : ISender
    {
        public int Reads { get; private set; }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Assert.IsType<GetMySettingsQuery>(request);
            Reads++;
            return Task.FromResult((TResponse)(object)answer());
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
