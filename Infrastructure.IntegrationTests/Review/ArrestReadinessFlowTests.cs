using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CloseArrest;
using Modules.Records.Application.Arrests.Commands.FinalizeArrest;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestReadiness;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// The arrest completeness checklist (roadmap 2.6) through the real pipeline: it reports only what the close policy and the
/// save already require, for the arrest the caller may see.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    [Fact]
    public async Task An_arrest_without_a_linked_name_is_told_it_needs_one()
    {
        var arrest = await CreateArrestAsync(AgencyA, named: false);
        ActAsOfficer();

        var readiness = await Send(new GetArrestReadinessQuery(arrest.Id));

        Assert.NotNull(readiness);
        Assert.Equal([ArrestReadinessItems.Arrestee], readiness.Missing);
        Assert.Equal("a linked name", readiness.MissingText);
        Assert.False(readiness.IsComplete);
    }

    [Fact]
    public async Task A_named_arrest_with_the_defaults_is_complete()
    {
        var arrest = await CreateArrestAsync(AgencyA, named: true);
        ActAsOfficer();

        var readiness = await Send(new GetArrestReadinessQuery(arrest.Id));

        Assert.NotNull(readiness);
        Assert.True(readiness.IsComplete);
        Assert.Equal(string.Empty, readiness.MissingText);
    }

    [Fact]
    public async Task The_arrest_type_is_missing_only_where_the_agency_requires_one()
    {
        var arrest = await CreateArrestAsync(AgencyA, named: true);
        ActAsOfficer();
        Assert.True((await Send(new GetArrestReadinessQuery(arrest.Id)))!.IsComplete);

        await using (var db = CreateDb())
        {
            db.PicklistSettings.Add(new PicklistSetting(JurisdictionId, AgencyA, PicklistTypes.ArrestType, isRequired: true));
            await db.SaveChangesAsync();
        }

        Assert.Equal([ArrestReadinessItems.ArrestType], (await Send(new GetArrestReadinessQuery(arrest.Id)))!.Missing);

        // Another agency's requirement is not this agency's.
        var other = await CreateArrestAsync(AgencyB, named: true);
        ActAs(OtherAgencySergeant, AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.True((await Send(new GetArrestReadinessQuery(other.Id)))!.IsComplete);
    }

    /// <summary>
    /// Usability item 7, "warn, don't block, on drafts": the arrest type the agency requires is listed, not demanded,
    /// until the arrest is finalized or closed, each refused without one. Another agency's setting is not this agency's.
    /// </summary>
    [Fact]
    public async Task Finalizing_and_closing_are_refused_without_the_arrest_type_the_agency_requires()
    {
        var arrest = await CreateArrestAsync(AgencyA, named: true);
        await using (var db = CreateDb())
        {
            db.PicklistSettings.Add(new PicklistSetting(JurisdictionId, AgencyB, PicklistTypes.ArrestType, isRequired: true));
            await db.SaveChangesAsync();
        }
        ActAsOfficer();
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, "Incident,Supplement");
        await Send(new OpenArrestCommand(arrest.Id));

        await using (var db = CreateDb())
        {
            db.PicklistSettings.Add(new PicklistSetting(JurisdictionId, AgencyA, PicklistTypes.ArrestType, isRequired: true));
            await db.SaveChangesAsync();
        }

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new FinalizeArrestCommand(arrest.Id)));
        Assert.Equal("arrest.finalize.type-required", refused.Code);
        // Closing too, even forced: a closed arrest is not edited again, so it would never get one.
        var closeRefused = await Assert.ThrowsAsync<DomainException>(() => Send(new CloseArrestCommand(arrest.Id, Force: true)));
        Assert.Equal("arrest.close.type-required", closeRefused.Code);
        await using (var db = CreateDb())
        {
            var stored = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrest.Id);
            Assert.False(stored.IsFinalized);
            Assert.Equal(RecordStatus.Open, stored.Status);
        }
        Assert.Equal([ArrestReadinessItems.ArrestType], (await Send(new GetArrestReadinessQuery(arrest.Id)))!.Missing);
    }

    /// <summary>
    /// A closed arrest cannot be locked to add a type, and an incident may need it final to close: one closed before the
    /// agency required a type is still finalized, and finalizing an arrest already final asks nothing.
    /// </summary>
    [Fact]
    public async Task A_closed_arrest_without_a_type_is_still_finalized_after_the_agency_requires_one()
    {
        var arrest = await CreateArrestAsync(AgencyA, named: true);
        var alreadyFinal = await CreateArrestAsync(AgencyA, named: true);
        ActAsOfficer();
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, "Incident,Supplement");
        await Send(new OpenArrestCommand(arrest.Id));
        await Send(new CloseArrestCommand(arrest.Id));
        await Send(new OpenArrestCommand(alreadyFinal.Id));
        await Send(new FinalizeArrestCommand(alreadyFinal.Id));

        await using (var db = CreateDb())
        {
            db.PicklistSettings.Add(new PicklistSetting(JurisdictionId, AgencyA, PicklistTypes.ArrestType, isRequired: true));
            await db.SaveChangesAsync();
        }

        await Send(new FinalizeArrestCommand(arrest.Id));
        await Send(new FinalizeArrestCommand(arrest.Id));
        // An open arrest final before the agency required a type: finalizing it again changes nothing and asks nothing.
        await Send(new FinalizeArrestCommand(alreadyFinal.Id));
        await using (var db = CreateDb())
        {
            var stored = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrest.Id);
            Assert.True(stored.IsFinalized);
            Assert.Null(stored.ArrestTypeId);
        }
    }

    [Fact]
    public async Task Finality_is_listed_only_where_the_jurisdiction_requires_it_to_close_and_clears_once_final()
    {
        var arrest = await CreateArrestAsync(AgencyA, named: true);
        ActAsOfficer();
        Assert.True((await Send(new GetArrestReadinessQuery(arrest.Id)))!.IsComplete);

        await using (var db = CreateDb())
        {
            db.JurisdictionConfigurations.Add(new JurisdictionConfiguration(JurisdictionId, mustCloseAllArrests: true, mustCloseAllCitations: false));
            await db.SaveChangesAsync();
        }

        var readiness = await Send(new GetArrestReadinessQuery(arrest.Id));
        Assert.Equal([ArrestReadinessItems.Finalized], readiness!.Missing);
        Assert.Equal("the arrest marked final", readiness.MissingText);

        await SetAsync(ConfigurationKeys.ReportApprovalRequired, "Incident,Supplement");
        await Send(new OpenArrestCommand(arrest.Id));
        await Send(new FinalizeArrestCommand(arrest.Id));
        Assert.True((await Send(new GetArrestReadinessQuery(arrest.Id)))!.IsComplete);
    }

    [Fact]
    public async Task Several_missing_items_are_listed_in_the_page_order_and_joined_as_a_phrase()
    {
        var arrest = await CreateArrestAsync(AgencyA, named: false);
        await using (var db = CreateDb())
        {
            db.PicklistSettings.Add(new PicklistSetting(JurisdictionId, AgencyA, PicklistTypes.ArrestType, isRequired: true));
            db.JurisdictionConfigurations.Add(new JurisdictionConfiguration(JurisdictionId, mustCloseAllArrests: true, mustCloseAllCitations: false));
            await db.SaveChangesAsync();
        }
        ActAsOfficer();

        var readiness = await Send(new GetArrestReadinessQuery(arrest.Id));

        Assert.Equal([ArrestReadinessItems.Arrestee, ArrestReadinessItems.ArrestType, ArrestReadinessItems.Finalized], readiness!.Missing);
        Assert.Equal("a linked name, an arrest type and the arrest marked final", readiness.MissingText);
    }

    [Fact]
    public async Task Another_agencys_arrest_is_not_found()
    {
        var arrest = await CreateArrestAsync(AgencyB, named: false);
        ActAsOfficer();

        Assert.Null(await Send(new GetArrestReadinessQuery(arrest.Id)));
    }

    [Fact]
    public async Task Reading_the_checklist_is_audited_as_a_view_of_the_arrest()
    {
        var arrest = await CreateArrestAsync(AgencyA, named: false);
        ActAsOfficer();

        await Send(new GetArrestReadinessQuery(arrest.Id));

        await using var db = CreateDb();
        Assert.Contains(
            await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == arrest.Id).Select(a => a.RequestName).ToListAsync(),
            name => name == nameof(GetArrestReadinessQuery));
    }

    private async Task<Arrest> CreateArrestAsync(Guid agencyId, bool named)
    {
        ActAs(Guid.NewGuid(), agencyId, RoleNames.Officer);
        await using var db = CreateDb();
        Name? name = named
            ? new Name(JurisdictionId, agencyId, NameTypes.Person, "DOYLE", "MARTY", null, null, null,
                new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, null)
            : null;
        if (name is not null)
            db.Names.Add(name);
        var arrest = new ArrestFactory().Create(JurisdictionId, agencyId, name?.Id, DateTime.UtcNow.AddDays(-2), _numbers.Next("AR-"), null);
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest;
    }
}
