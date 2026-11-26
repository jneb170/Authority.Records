using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Modules.Records.Application.Names.DriversLicenseScan;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Names;

/// <summary>
/// Driver licence scan to prefill (roadmap 2.1): the page that hosts the panel keeps the last scan to add
/// the card's address once the record exists. When the panel drops its scan (Clear results, or a later scan
/// that could not be read) it tells the page, and a slow read of an earlier card never replaces a later one.
/// Otherwise card A's address is added to whoever is created next.
/// </summary>
public sealed class DriversLicenseScanPanelTests
{
    private static readonly DriversLicenseScanDto CardA = Card("ALPHA");
    private static readonly DriversLicenseScanDto CardB = Card("BRAVO");

    [Fact]
    public async Task AnEarlierScanFinishingLast_IsIgnored()
    {
        await using var fixture = await Fixture.StartAsync();

        var first = fixture.ScanAsync("card A");
        var second = fixture.ScanAsync("card B");
        fixture.Service.Complete("card B", CardB);
        await second;
        fixture.Service.Complete("card A", CardA);
        await first;

        Assert.Equal([CardB], fixture.Host.Scanned);
        Assert.Equal(0, fixture.Host.Cleared);
    }

    [Fact]
    public async Task AScanThatCannotBeRead_AfterAGoodOne_ClearsThePage()
    {
        await using var fixture = await Fixture.StartAsync();

        var good = fixture.ScanAsync("card A");
        fixture.Service.Complete("card A", CardA);
        await good;
        var bad = fixture.ScanAsync("garbage");
        fixture.Service.Complete("garbage", new DriversLicenseScanDto { Success = false, Error = "Not a licence." });
        await bad;

        Assert.Equal([CardA], fixture.Host.Scanned);
        Assert.Equal(1, fixture.Host.Cleared);
    }

    [Fact]
    public async Task AScanThatThrows_ClearsThePage()
    {
        await using var fixture = await Fixture.StartAsync();

        var good = fixture.ScanAsync("card A");
        fixture.Service.Complete("card A", CardA);
        await good;
        var broken = fixture.ScanAsync("broken");
        fixture.Service.Fail("broken", new InvalidOperationException("boom"));
        await broken;

        Assert.Equal(1, fixture.Host.Cleared);
    }

    [Fact]
    public async Task ClearResults_ClearsThePage_AndDropsAScanStillBeingRead()
    {
        await using var fixture = await Fixture.StartAsync();

        var good = fixture.ScanAsync("card A");
        fixture.Service.Complete("card A", CardA);
        await good;
        var pending = fixture.ScanAsync("card B");
        await fixture.Renderer.Dispatcher.InvokeAsync(() => fixture.Host.Panel!.ClearAsync());
        fixture.Service.Complete("card B", CardB);
        await pending;

        Assert.Equal([CardA], fixture.Host.Scanned);
        Assert.Equal(1, fixture.Host.Cleared);
    }

    private static DriversLicenseScanDto Card(string lastName) => new()
    {
        Success = true,
        LastName = lastName,
        Address = new DriversLicenseScanAddress($"1 {lastName} St", null, "Austin", "TX", null, "78701", "US", null),
    };

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;

        private Fixture(ServiceProvider provider, HtmlRenderer renderer, Host host, ControlledScanService service)
        {
            _provider = provider;
            Renderer = renderer;
            Host = host;
            Service = service;
        }

        public HtmlRenderer Renderer { get; }
        public Host Host { get; }
        public ControlledScanService Service { get; }

        public static async Task<Fixture> StartAsync()
        {
            var service = new ControlledScanService();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IDriversLicenseScanService>(service);
            services.AddSingleton<IJSRuntime, DisconnectedJsRuntime>();
            var provider = services.BuildServiceProvider();
            var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
            Host? host = null;
            await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(Host.Created)] = (Action<Host>)(h => host = h) })));
            Assert.NotNull(host?.Panel);
            return new Fixture(provider, renderer, host!, service);
        }

        /// <summary>Hands the panel a scan, as licenseScan.js does; completes when the panel is done with it.</summary>
        public Task ScanAsync(string text) => Renderer.Dispatcher.InvokeAsync(() => Host.Panel!.OnScanCaptured(text));

        public async ValueTask DisposeAsync()
        {
            await Renderer.DisposeAsync();
            await _provider.DisposeAsync();
        }
    }

    private sealed class Host : ComponentBase
    {
        /// <summary>Hands the test the host, which HtmlRenderer does not return.</summary>
        [Parameter] public Action<Host>? Created { get; set; }

        protected override void OnInitialized() => Created?.Invoke(this);

        public DriversLicenseScanPanel? Panel { get; private set; }
        public List<DriversLicenseScanDto> Scanned { get; } = [];
        public int Cleared { get; private set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<DriversLicenseScanPanel>(0);
            builder.AddAttribute(1, nameof(DriversLicenseScanPanel.OnScanned),
                EventCallback.Factory.Create<DriversLicenseScanDto>(this, scan => Scanned.Add(scan)));
            builder.AddAttribute(2, nameof(DriversLicenseScanPanel.OnCleared),
                EventCallback.Factory.Create(this, () => Cleared++));
            builder.AddComponentReferenceCapture(3, panel => Panel = (DriversLicenseScanPanel)panel);
            builder.CloseComponent();
        }
    }

    /// <summary>
    /// Each read waits until the test completes it, so the test decides the order reads finish in. The panel
    /// reaches <see cref="ReadAsync"/> when the renderer's dispatcher runs it, which can be after the test has
    /// already called <see cref="Complete"/>; both sides therefore get-or-add the same source, so the order
    /// they arrive in cannot matter.
    /// </summary>
    private sealed class ControlledScanService : IDriversLicenseScanService
    {
        private readonly Dictionary<string, TaskCompletionSource<DriversLicenseScanDto>> _reads = [];

        private TaskCompletionSource<DriversLicenseScanDto> ReadFor(string payload)
        {
            lock (_reads)
            {
                if (!_reads.TryGetValue(payload, out var read))
                    _reads[payload] = read = new TaskCompletionSource<DriversLicenseScanDto>(TaskCreationOptions.RunContinuationsAsynchronously);
                return read;
            }
        }

        public Task<DriversLicenseScanDto> ReadAsync(string? payload) => ReadFor(payload!).Task;

        public void Complete(string payload, DriversLicenseScanDto result) => ReadFor(payload).SetResult(result);

        public void Fail(string payload, Exception ex) => ReadFor(payload).SetException(ex);

        public Task<AddLicenseAddressResult> AddAddressToNewNameAsync(long nameRecordNumber, DriversLicenseScanAddress address, DateTime? asOf) =>
            throw new NotSupportedException();
    }

    private sealed class DisconnectedJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("No browser in this test.");

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("No browser in this test.");
    }
}
