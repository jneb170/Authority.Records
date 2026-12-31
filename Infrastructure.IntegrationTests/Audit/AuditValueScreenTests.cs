using System.Text.Json;
using Infrastructure.IntegrationTests.Restrictions;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.UpdatePropertyItemDetails;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Saved;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// An old or new value is shown to nobody the record's own pages keep it from (the 1.4 specification, "Old and new values"): a row taken off or put aside,
/// a part that takes a permission of its own, a saved report that is its owner's.
/// </summary>
public sealed class AuditValueScreenTests : AuditLogOfRecordsHarness, IAsyncLifetime
{
    private readonly TestUploads _uploads = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    /// <summary>The kinds of row of every change the reader of the moment is shown, and the text of them all.</summary>
    private async Task<(HashSet<string> Kinds, string Text)> ShownAsync()
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        var text = new System.Text.StringBuilder();
        foreach (var row in await RowsAsync())
            if (row.Payload.Length > 0 && JsonDocument.Parse(row.Payload).RootElement.TryGetProperty(AuditLogReadModel.ValuesProperty, out var changes))
            {
                text.Append(changes.GetRawText());
                kinds.UnionWith(changes.EnumerateArray().Select(c => c.GetProperty("Entity").GetString()!));
            }
        return (kinds, text.ToString());
    }

    private void AsEditor()
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
    }

    [Fact]
    public async Task A_deleted_narratives_words_are_for_who_may_see_deleted_narratives()
    {
        AsEditor();
        var incidentId = await CreateIncidentAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, incidentId, "Fence", "The gate was open."));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.Narratives.Select(n => n.Id).SingleAsync();
        await Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, "Fence", "The gate was shut.")));

        AsReaderWithout(Permissions.RecordsDelete);
        Assert.Contains("The gate was shut.", (await ShownAsync()).Text);

        AsEditor();
        await Send(new SoftDeleteNarrativeCommand(narrativeId));

        AsReaderWithout(Permissions.RecordsDelete);
        Assert.DoesNotContain("The gate was", (await ShownAsync()).Text);
        AsCustodian();
        Assert.Contains("The gate was shut.", (await ShownAsync()).Text);
    }

    [Fact]
    public async Task A_removed_files_name_and_title_are_for_who_may_see_removed_files()
    {
        AsEditor();
        var incidentId = await CreateIncidentAsync();
        var file = (await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, incidentId, await _uploads.BufferAsync(TestUploads.Jpeg()),
            "ScenePhotograph", "Quillfeather yard"))).Id;

        AsReaderWithout(Permissions.RecordsDelete);
        Assert.Contains("Quillfeather", (await ShownAsync()).Text);

        AsEditor();
        await Send(new RemoveAttachmentCommand(file, "Wrong record."));

        AsReaderWithout(Permissions.RecordsDelete);
        Assert.DoesNotContain(nameof(Attachment), (await ShownAsync()).Kinds);
        AsCustodian();
        Assert.Contains("Quillfeather", (await ShownAsync()).Text);
    }

    [Fact]
    public async Task A_removed_hazard_note_is_for_who_may_change_the_location()
    {
        AsEditor();
        var locationId = await CreateLocationAsync("1410 Quorum Dr");
        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.PremiseHazard, "Dog", "Dog", 1, isSystemDefault: true));
            await db.SaveChangesAsync();
        }
        var noteId = await Send(new WritePremiseNoteCommand(locationId, "Dog", "Quillfeather behind the gate", "Officer"));

        AsReaderWithout(Permissions.LocationWrite);
        Assert.Contains("Quillfeather", (await ShownAsync()).Text);

        AsEditor();
        var note = Assert.Single((await Send(new GetPremiseNotesQuery(locationId)))!.Notes, n => n.Id == noteId);
        await Send(new RemovePremiseNoteCommand(locationId, noteId, "The dog moved away", note.Version));

        AsReaderWithout(Permissions.LocationWrite);
        Assert.DoesNotContain("Quillfeather", (await ShownAsync()).Text);
        AsCustodian();
        Assert.Contains("Quillfeather", (await ShownAsync()).Text);
    }

    [Fact]
    public async Task Somebody_on_a_report_takes_the_permission_that_shows_people()
    {
        AsEditor();
        var (nameId, incidentId) = (await CreateNameAsync("ORTEGA", "LENA"), await CreateIncidentAsync());
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));

        AsCustodian();
        Assert.Contains(nameof(NameInvolvement), (await ShownAsync()).Kinds);
        AsReaderWithout(Permissions.NameRead);
        Assert.DoesNotContain(nameof(NameInvolvement), (await ShownAsync()).Kinds);
    }

    /// <summary>
    /// A stolen vehicle is property on the report, whose copy takes the vehicle's make, model and numbers (1.9, D24): the property's screens keep them, and
    /// which vehicle it is, from somebody who may not read vehicles.
    /// </summary>
    [Fact]
    public async Task A_vehicle_entered_as_property_takes_the_permission_that_shows_vehicles()
    {
        AsEditor();
        var (first, second) = (await CarAsync("ACCORD"), await CarAsync("CIVIC"));
        var incidentId = await CreateIncidentAsync();
        var item = (await Send(new CreatePropertyItemCommand(Stolen(first)))).Id;
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null, new ReportPropertyFactsInput { Remarks = "Taken overnight" }));
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Stolen(second))));

        AsCustodian();
        var all = (await ShownAsync()).Text;
        Assert.All(["ACCORD", second.ToString(), "Taken overnight"], said => Assert.Contains(said, all));
        AsReaderWithout(Permissions.VehicleRead);
        var some = (await ShownAsync()).Text;
        Assert.Contains("Taken overnight", some);
        Assert.All(["ACCORD", "CIVIC", first.ToString(), second.ToString()], said => Assert.DoesNotContain(said, some));

        async Task<Guid> CarAsync(string model) => (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Unknown, MakeCode = "HOND", Model = model, VehicleTypeCode = VehicleTypes.Automobile,
        }, null))).Id;

        static PropertyItemDetailsInput Stolen(Guid vehicleId) => new()
        {
            PropertyDescriptionCode = "03", IsIdentifiable = false, SerialNumberState = PropertySerialStates.Unknown, VehicleId = vehicleId,
        };
    }

    [Fact]
    public async Task A_saved_report_of_ones_own_is_shown_to_its_owner_and_to_who_manages_the_settings()
    {
        AsEditor();
        var definition = new ReportDefinition { Source = ReportFieldCatalog.Incidents, Output = ReportOutput.Rows, RowFields = [ReportFieldCatalog.Status] };
        var saved = await Send(new SaveReportCommand(null, null, "Quillfeather burglaries", null, definition));
        await Send(new SaveReportCommand(saved.Id, saved.Version, "Quillfeather robberies", null, definition));

        Assert.Contains("Quillfeather burglaries", (await ShownAsync()).Text);
        AsCustodian();
        Assert.Contains("Quillfeather burglaries", (await ShownAsync()).Text);
        AsReaderWithout(Permissions.AdminConfig);
        Assert.DoesNotContain(nameof(SavedReport), (await ShownAsync()).Kinds);

        AsEditor();
        var version = (await Send(new GetSavedReportQuery(saved.Id))).Version;
        await Send(new ShareReportCommand(saved.Id, version, ReportSharing.Agency, []));
        AsReaderWithout(Permissions.AdminConfig);
        Assert.Contains("Quillfeather burglaries", (await ShownAsync()).Text);

        // Its name and description are typed, and may name a victim.
        await PseudonymInForceAsync();
        AsReaderWithout(Permissions.RecordsPseudonym);
        Assert.DoesNotContain(nameof(SavedReport), (await ShownAsync()).Kinds);
    }
}
