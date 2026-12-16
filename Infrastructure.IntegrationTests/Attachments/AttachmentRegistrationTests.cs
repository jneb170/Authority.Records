using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure;
using Shared.Infrastructure.Attachments;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// Attachments' files as <c>AddInfrastructure()</c> wires them (roadmap 1.8, D14, D18, D20 with A6): the store, the
/// buffer and the scanner resolve, the buffer's clean-up runs as a hosted service (which the test hosts remove, so nothing
/// else would notice it dropped), and a host refuses to start with a scanner it does not know or an upload limit out of
/// range.
/// </summary>
public sealed class AttachmentRegistrationTests : IDisposable
{
    private readonly string _contentRoot = Directory.CreateTempSubdirectory("attachment-registration-tests-").FullName;

    [Fact]
    public void TheStoreBufferAndScanner_Resolve_AndTheBufferIsCleanedAtStartUp()
    {
        using var provider = Build(out var services);

        Assert.IsType<LocalRecordFileStore>(provider.GetRequiredService<IRecordFileStore>());
        Assert.IsType<LocalAttachmentUploadBuffer>(provider.GetRequiredService<IAttachmentUploadBuffer>());
        Assert.IsType<NoAttachmentScanner>(provider.GetRequiredService<IAttachmentScanner>());
        Assert.Equal(Path.Combine(_contentRoot, "uploads", "attachments"), provider.GetRequiredService<RecordFileStorePaths>().Root);
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(AttachmentIncomingCleanup));
        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    [Theory]
    [InlineData("Attachments:Scanner", "ClamAV")]
    [InlineData("Attachments:MaxUploadMegabytes", "0")]
    [InlineData("Attachments:MaxUploadMegabytes", "250")]
    public void AHostWithAnUnknownScannerOrALimitOutOfRange_DoesNotStart(string key, string value)
    {
        using var provider = Build(out _, (key, value));

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
    }

    [Theory]
    [InlineData("None")]
    [InlineData("")]
    public void NoScanner_IsAScannerSetting_TheHostStartsWith(string scanner)
    {
        using var provider = Build(out _, ("Attachments:Scanner", scanner));

        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    public void Dispose() => Directory.Delete(_contentRoot, recursive: true);

    private ServiceProvider Build(out ServiceCollection services, params (string Key, string Value)[] settings)
    {
        var values = new Dictionary<string, string?>
        {
            [DatabaseProviderResolver.ProviderConfigKey] = "Sqlite",
            [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAppConnectionStringName}"] = "Data Source=:memory:",
            [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAuthConnectionStringName}"] = "Data Source=:memory:",
            ["Attachments:StoragePath"] = Path.Combine("uploads", "attachments"),
        };
        foreach (var (key, value) in settings)
            values[key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IHostEnvironment>(new TestEnvironment(_contentRoot));
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<AppDbContext>());
        services.AddInfrastructure(configuration);
        return services.BuildServiceProvider();
    }

    private sealed class TestEnvironment(string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Authority.Records.Tests";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
