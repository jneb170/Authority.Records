using MediatR;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Services;

public sealed class HotkeyConfigService : IHotkeyConfigService
{
    private readonly ISender _sender;

    // Lazy<Task<T>> ensures only ONE DB call is ever made, even if multiple
    // components call GetBindingsAsync() concurrently before the first completes.
    private Lazy<Task<HotkeyBindings>>? _lazy;

    public HotkeyConfigService(ISender sender) => _sender = sender;

    public Task<HotkeyBindings> GetBindingsAsync()
    {
        _lazy ??= new Lazy<Task<HotkeyBindings>>(LoadAsync);
        return _lazy.Value;
    }

    // What applies to the signed-in person: the agency's shortcuts, with their own in place of any they set (roadmap 5.3 and
    // 3.11), the same answer the React app has. The defaults when it cannot be read.
    private async Task<HotkeyBindings> LoadAsync()
    {
        try
        {
            var mine = (await _sender.Send(new GetMySettingsQuery())).Settings.ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
            return new HotkeyBindings(
                mine[ConfigurationKeys.HotkeyNew]!, mine[ConfigurationKeys.HotkeyModify]!,
                mine[ConfigurationKeys.HotkeySave]!, mine[ConfigurationKeys.HotkeyRelease]!);
        }
        catch
        {
            return HotkeyBindings.Default;
        }
    }

    public void InvalidateCache() => _lazy = null;
}
