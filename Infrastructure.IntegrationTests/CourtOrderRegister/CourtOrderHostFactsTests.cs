using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>What the host states of its copies, as the certificate of a court order reads it (roadmap 1.20 PR 10a, amendment A3).</summary>
public sealed class CourtOrderHostFactsTests
{
    private static ICourtOrderHostFacts Facts(params (string Key, string Value)[] stated)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(stated.ToDictionary(s => $"{CourtOrderOptions.SectionName}:{s.Key}", s => (string?)s.Value)).Build();
        var services = new ServiceCollection();
        services.Configure<CourtOrderOptions>(configuration.GetSection(CourtOrderOptions.SectionName));
        services.AddSingleton<ICourtOrderHostFacts, CourtOrderHostFacts>();
        return services.BuildServiceProvider().GetRequiredService<ICourtOrderHostFacts>();
    }

    [Fact]
    public void What_the_host_lists_is_read_from_its_configuration()
    {
        var facts = Facts(("BackupRetentionDays", "35"), ("PreservedBackups:0", " The snapshot of 12 December 2026 "), ("PreservedBackups:1", " "),
            ("OtherCopies:0", "The copy made before a deployment, until the next one"));

        Assert.Equal(35, facts.BackupRetentionDays);
        Assert.Equal(["The snapshot of 12 December 2026"], facts.PreservedBackups);
        Assert.Equal(["The copy made before a deployment, until the next one"], facts.OtherCopies);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("2000000000")]
    public void Without_a_usable_number_of_days_the_host_has_not_stated_it(string? days)
    {
        var facts = days is null ? Facts() : Facts(("BackupRetentionDays", days));

        Assert.Null(facts.BackupRetentionDays);
        Assert.Empty(facts.PreservedBackups);
        Assert.Empty(facts.OtherCopies);
    }
}
