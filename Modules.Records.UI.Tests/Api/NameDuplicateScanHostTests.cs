using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Tests.Demo;
using Shared.Infrastructure.Names;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The scheduled scan for possible duplicate names in the real host, whose user context does not answer "no" where nobody is signed in
/// but throws. The scan failed there on the first name with a detail (an alias, another date of birth, a number), and so did every scan
/// after it, while each test of the scan ran it as somebody. A host of its own: the scan works through every jurisdiction there is.
/// </summary>
public sealed class NameDuplicateScanHostTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_scheduled_scan_runs_with_nobody_signed_in_and_puts_what_it_finds_on_the_queue()
    {
        using var reviewer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        var last = $"Dup{Guid.NewGuid():N}"[..18];
        async Task<Guid> PersonAsync(string lastName) => (await JsonAsync(await reviewer.PostAsync("/api/v1/names",
                new { nameType = "Person", lastOrBusinessName = lastName, firstName = "Jordan", dateOfBirth = "1990-03-14" }), HttpStatusCode.Created))
            .GetProperty("name").GetProperty("id").GetGuid();
        var known = await PersonAsync(last);
        var other = await PersonAsync($"Else{Guid.NewGuid():N}"[..18]);
        await JsonAsync(await reviewer.PostAsync($"/api/v1/names/{other}/aliases", new { lastOrBusinessName = last, firstName = "Jordan" }));

        using var logs = new DemoDatasetSeedTests.CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(logging => logging.AddProvider(logs));
        using var scan = ActivatorUtilities.CreateInstance<NameDuplicateScanService>(host.Services, loggers.CreateLogger<NameDuplicateScanService>());
        await scan.RunOnceAsync(CancellationToken.None);

        Assert.Empty(logs.Warnings);
        var queue = await JsonAsync(await reviewer.GetAsync("/api/v1/names/duplicates"));
        var pair = Assert.Single(queue.GetProperty("items").EnumerateArray());
        Assert.Equal(new[] { known, other }.Order(),
            new[] { pair.GetProperty("first").GetProperty("nameId").GetGuid(), pair.GetProperty("second").GetProperty("nameId").GetGuid() }.Order());
    }
}
