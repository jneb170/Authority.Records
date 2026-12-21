using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// An arrest and a citation created with no number entered are numbered in the agency's own format (roadmap 1.26), through
/// the commands the screens and the API send. <see cref="RecordNumberFormatReaderTests"/> covers the incident's, and the
/// two commands that only hand out a number.
/// </summary>
public sealed class NumberedOnCreateTests : MasterIndexHarness
{
    [Theory]
    [InlineData(null, null, @"^AR-\d{4}-000001$", @"^CT-\d{4}-000001$")]
    [InlineData("BC-yy-xxxxx", "T-yyyy-xxx", @"^BC-\d{2}-00001$", @"^T-\d{4}-001$")]
    public async Task An_arrest_and_a_citation_with_no_number_take_the_agencys_format(
        string? arrestFormat, string? citationFormat, string arrestNumber, string citationNumber)
    {
        if (arrestFormat is not null)
            await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ArrestFormat, arrestFormat));
        if (citationFormat is not null)
            await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationFormat, citationFormat));
        var suspect = await CreateNameAsync("Numbered", "Nora", new DateTime(1980, 6, 1));
        // Noon some days ago: never in the future, and never an hour the clocks repeat or skip.
        var at = TestAgencyTime.Now.Date.AddDays(-3).AddHours(12);

        var arrest = await Send(new CreateArrestCommand(suspect, at, []));
        var citation = await Send(new CreateCitationCommand("Speeding", at, []));

        await using var db = CreateDb();
        Assert.Matches(arrestNumber, await db.Arrests.Where(a => a.RecordNumber == arrest).Select(a => a.ArrestNum).SingleAsync());
        Assert.Matches(citationNumber, await db.Citations.Where(c => c.RecordNumber == citation).Select(c => c.CitationNum).SingleAsync());
    }
}
