using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's one sworn affidavit (post-MVP item 12, PR 2) through the real host: a fresh database's robbery arrest holds it, written by
/// its arresting officer, printed by the host's own renderer and sworn to before the sergeant.
/// </summary>
public sealed class DemoAffidavitTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    [Fact]
    public async Task The_robbery_arrest_has_its_officers_affidavit_sworn_with_the_print_that_was_signed()
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var affidavit = Assert.Single(await db.ArrestAffidavits.IgnoreQueryFilters().AsNoTracking().ToListAsync());
        Assert.Equal((1, $"{DemoOfficers.Chen.FirstName} {DemoOfficers.Chen.LastName}", DemoOfficers.Chen.Badge, "Sgt. Leslie Thompson", "Peace Officer"),
            (affidavit.Number, affidavit.AffiantName, affidavit.AffiantBadge, affidavit.OathGiverName, affidavit.OathGiverTitle));
        Assert.Equal(2, affidavit.ChargeLines.Count);

        var file = Assert.Single(await db.ArrestAffidavitFiles.IgnoreQueryFilters().AsNoTracking().ToListAsync());
        Assert.Equal(affidavit.SignedFileId, file.Id);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(file.Content, 0, 4));
        // Sworn in the minute it was printed: never before the paper existed, by more than the seconds a time typed has not.
        Assert.InRange(affidavit.SwornAtUtc!.Value, file.CreatedAtUtc.AddMinutes(-1), file.CreatedAtUtc.AddMinutes(1));

        Assert.Equal(DemoDataset.SwornStatement,
            await db.Narratives.IgnoreQueryFilters().AsNoTracking().Where(n => n.Id == affidavit.NarrativeId).Select(n => n.Content).SingleAsync());
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("affidavit", StringComparison.OrdinalIgnoreCase));
    }
}
