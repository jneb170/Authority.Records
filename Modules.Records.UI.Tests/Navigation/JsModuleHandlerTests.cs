using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Shared.Infrastructure.Maintenance;
using Modules.Records.UI.Services;
using Modules.Records.UI.Shared;

namespace Modules.Records.UI.Tests.Navigation;

/// <summary>
/// The page-wide shortcut listener's first render awaits the agency's bindings and the import of shortcuts.js. A page
/// left during either disposes the component first; what arrives afterwards must be put away, not registered with a
/// reference that is already disposed (an ObjectDisposedException on the circuit, seen in the PostgreSQL smoke crawl).
/// </summary>
public sealed class KeyboardShortcutHandlerTests
{
    // A render that went on to an import nobody answers would wait forever: fail instead.
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_page_left_while_the_module_loads_registers_nothing_and_disposes_the_late_module()
    {
        var js = new FakeJsRuntime();
        var handler = Create(js, new FakeHotkeys());

        var render = FirstRender(handler);
        await js.ImportRequested.Task.WaitAsync(Timeout);
        await handler.DisposeAsync();
        js.CompleteImport();
        await render.WaitAsync(Timeout);

        Assert.Empty(js.Module.Calls);
        Assert.True(js.Module.Disposed);
    }

    [Fact]
    public async Task A_page_left_while_the_bindings_load_imports_nothing()
    {
        var js = new FakeJsRuntime();
        var hotkeys = new FakeHotkeys(held: true);
        var handler = Create(js, hotkeys);

        var render = FirstRender(handler);
        await handler.DisposeAsync();
        hotkeys.Release();
        await render.WaitAsync(Timeout);

        Assert.False(js.ImportRequested.Task.IsCompleted);
    }

    [Fact]
    public async Task A_page_that_stays_registers_its_shortcuts_and_unregisters_them_on_dispose()
    {
        var js = new FakeJsRuntime();
        var handler = Create(js, new FakeHotkeys());

        var render = FirstRender(handler);
        js.CompleteImport();
        await render.WaitAsync(Timeout);
        await handler.DisposeAsync();

        Assert.Equal(["registerShortcuts", "unregisterShortcuts"], js.Module.Calls);
        Assert.True(js.Module.Disposed);
    }

    private static KeyboardShortcutHandler Create(IJSRuntime js, IHotkeyConfigService hotkeys)
    {
        var handler = new KeyboardShortcutHandler();
        Inject(handler, typeof(IJSRuntime), js);
        Inject(handler, typeof(IHotkeyConfigService), hotkeys);
        Inject(handler, typeof(IKeyboardShortcutService), new FakeShortcuts());
        return handler;
    }

    /// <summary>Sets the component's @inject property of that type, as the renderer does.</summary>
    internal static void Inject(object component, Type service, object value)
    {
        var property = component.GetType()
            .GetProperties(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(p => p.PropertyType == service);
        property.SetValue(component, value);
    }

    private static Task FirstRender(KeyboardShortcutHandler handler) =>
        (Task)typeof(KeyboardShortcutHandler)
            .GetMethod("OnAfterRenderAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(handler, [true])!;

    internal sealed class FakeJsRuntime : IJSRuntime
    {
        private readonly TaskCompletionSource<IJSObjectReference> _import =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ImportRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public FakeModule Module { get; } = new();

        public void CompleteImport() => _import.SetResult(Module);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Assert.Equal("import", identifier);
            ImportRequested.TrySetResult();
            return (TValue)await _import.Task;
        }
    }

    internal sealed class FakeModule : IJSObjectReference
    {
        public List<string> Calls { get; } = [];
        public bool Disposed { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            // The interop serializer reads each reference's value, which throws once the reference is disposed.
            foreach (var arg in args ?? [])
                if (arg?.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(DotNetObjectReference<>))
                {
                    try
                    {
                        _ = type.GetProperty("Value")!.GetValue(arg);
                    }
                    catch (TargetInvocationException e) when (e.InnerException is not null)
                    {
                        throw e.InnerException;
                    }
                }
            Calls.Add(identifier);
            return ValueTask.FromResult(default(TValue)!);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeHotkeys(bool held = false) : IHotkeyConfigService
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released.SetResult();

        public async Task<HotkeyBindings> GetBindingsAsync()
        {
            if (held) await _released.Task;
            return HotkeyBindings.Default;
        }

        public Task<HotkeyBindings> GetAgencyBindingsAsync() => Task.FromResult(HotkeyBindings.Default);

        public void InvalidateCache() { }
    }

    private sealed class FakeShortcuts : IKeyboardShortcutService
    {
        public event Action? OnNew { add { } remove { } }
        public event Action? OnModify { add { } remove { } }
        public event Action? OnRelease { add { } remove { } }
        public event Action? OnSave { add { } remove { } }
        public void Invoke(string key) { }
    }
}

/// <summary>The same first-render shape in the activity listener that keeps the idle read-model rebuild away.</summary>
public sealed class ApplicationActivityHandlerTests
{
    [Fact]
    public async Task A_page_left_while_the_module_loads_registers_nothing_and_disposes_the_late_module()
    {
        var js = new KeyboardShortcutHandlerTests.FakeJsRuntime();
        var handler = Create(js);

        var render = FirstRender(handler);
        await js.ImportRequested.Task.WaitAsync(KeyboardShortcutHandlerTests.Timeout);
        await handler.DisposeAsync();
        js.CompleteImport();
        await render.WaitAsync(KeyboardShortcutHandlerTests.Timeout);

        Assert.Empty(js.Module.Calls);
        Assert.True(js.Module.Disposed);
    }

    [Fact]
    public async Task A_page_that_stays_registers_the_listener_and_unregisters_it_on_dispose()
    {
        var js = new KeyboardShortcutHandlerTests.FakeJsRuntime();
        var handler = Create(js);

        var render = FirstRender(handler);
        js.CompleteImport();
        await render.WaitAsync(KeyboardShortcutHandlerTests.Timeout);
        await handler.DisposeAsync();

        Assert.Equal(["registerActivityTracking", "unregisterActivityTracking"], js.Module.Calls);
        Assert.True(js.Module.Disposed);
    }

    private static ApplicationActivityHandler Create(IJSRuntime js)
    {
        var handler = new ApplicationActivityHandler();
        KeyboardShortcutHandlerTests.Inject(handler, typeof(IJSRuntime), js);
        KeyboardShortcutHandlerTests.Inject(handler, typeof(NavigationManager), new FakeNavigation());
        KeyboardShortcutHandlerTests.Inject(handler, typeof(IApplicationActivityTracker), new FakeActivity());
        return handler;
    }

    private static Task FirstRender(ApplicationActivityHandler handler) =>
        (Task)typeof(ApplicationActivityHandler)
            .GetMethod("OnAfterRenderAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(handler, [true])!;

    private sealed class FakeNavigation : NavigationManager
    {
        public FakeNavigation() => Initialize("http://localhost/", "http://localhost/");
    }

    private sealed class FakeActivity : IApplicationActivityTracker
    {
        public DateTime LastActivityUtc => DateTime.UtcNow;
        public bool HasRecentActivity(TimeSpan threshold, DateTime nowUtc) => true;
        public void RecordActivity(DateTime? activityUtc = null) { }
        public Task WaitForActivityAsync(DateTime observedLastActivityUtc, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>The licence-scan panel: a page left while licenseScan.js loads attaches nothing to the input that is gone.</summary>
public sealed class DriversLicenseScanPanelTests
{
    [Fact]
    public async Task A_page_left_while_the_module_loads_attaches_nothing_and_disposes_the_late_module()
    {
        var js = new KeyboardShortcutHandlerTests.FakeJsRuntime();
        var panel = new Modules.Records.UI.Components.DriversLicenseScanPanel();
        KeyboardShortcutHandlerTests.Inject(panel, typeof(IJSRuntime), js);

        var render = (Task)typeof(Modules.Records.UI.Components.DriversLicenseScanPanel)
            .GetMethod("OnAfterRenderAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(panel, [true])!;
        await js.ImportRequested.Task.WaitAsync(KeyboardShortcutHandlerTests.Timeout);
        await panel.DisposeAsync();
        js.CompleteImport();
        await render.WaitAsync(KeyboardShortcutHandlerTests.Timeout);

        Assert.Empty(js.Module.Calls);
        Assert.True(js.Module.Disposed);
    }
}
