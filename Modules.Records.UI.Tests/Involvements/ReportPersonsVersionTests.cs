using System.Reflection;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;
using static Modules.Records.UI.Tests.Nibrs.IncidentNibrsClearanceTests;

namespace Modules.Records.UI.Tests.Involvements;

/// <summary>
/// The incident version a person's row sends from the classic incident page (roadmap 1.27 follow-up). The row is read
/// again on save. While it is still the row Edit opened on, that read's version is sent, so the incident's save meanwhile
/// does not refuse it. Once the read shows the row otherwise, as a withdrawn pseudonym does (the description in full, no
/// longer withheld), the version Edit opened with is sent, so the server refuses the screened row.
/// </summary>
public sealed class ReportPersonsVersionTests : IDisposable
{
    private static readonly Guid IncidentId = Guid.NewGuid();
    private static readonly Guid InvolvementId = Guid.NewGuid();
    private static readonly Guid VictimRole = Guid.NewGuid();
    private readonly BunitContext _context = new();
    private readonly FakePersons _persons = new();

    public ReportPersonsVersionTests()
    {
        _context.Services.AddSingleton<IReportPersonService>(_persons);
        _context.Services.AddSingleton<IAgencyClock>(new FakeClock());
        _context.Services.AddSingleton(DispatchProxy.Create<IPicklistService, NoPicklistItems>());
        // The name search that adding a person opens; never opened here.
        _context.Services.AddSingleton(DispatchProxy.Create<INameService, Unused>());
        // Edit is offered under the records.write policy.
        _context.AddAuthorization().SetAuthorized("officer").SetPolicies(Permissions.RecordsWrite);
    }

    /// <summary>The victim's row, its description screened by a pseudonym or shown in full.</summary>
    private static ReportPersonsDto Row(Guid version, bool withdrawn = false) =>
        new([
            new ReportPersonDto(InvolvementId, withdrawn ? Guid.NewGuid() : Guid.Empty, null, false, VictimRole, "V", "Victim", 1, null,
                null, null, null, null, null, withdrawn ? "Alma Pseudovictim wore a red coat." : "[A.B.] wore a red coat.", false,
                new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc))
            {
                DescriptionWithheld = !withdrawn,
                NameWithheld = !withdrawn,
                IncidentVersion = version,
            },
        ], []);

    private IRenderedComponent<ReportPersonsSection> Render() =>
        _context.Render<ReportPersonsSection>(p => p
            .Add(c => c.OwnerType, InvolvementOwnerTypes.Incident)
            .Add(c => c.OwnerId, IncidentId)
            .Add(c => c.CanModify, true));

    private static void Click(IRenderedComponent<ReportPersonsSection> section, string text) =>
        section.FindAll("button").First(b => b.TextContent.Trim() == text).Click();

    [Fact]
    public void The_incidents_save_meanwhile_leaves_the_row_as_it_was_so_its_newer_version_is_sent()
    {
        var opened = Guid.NewGuid();
        var saved = Guid.NewGuid();
        _persons.Data = Row(opened);
        var section = Render();
        Click(section, "Edit");

        // The page saved the incident; the section has not read the people again, the save does.
        _persons.Data = Row(saved);
        Click(section, "Save");

        section.WaitForAssertion(() => Assert.Equal([saved], _persons.SentVersions));
    }

    [Fact]
    public void A_read_that_shows_the_row_otherwise_keeps_the_version_edit_opened_with()
    {
        var opened = Guid.NewGuid();
        _persons.Data = Row(opened);
        var section = Render();
        Click(section, "Edit");

        // The pseudonym withdrawn meanwhile: the row shows the description in full, and the incident a newer version.
        _persons.Data = Row(Guid.NewGuid(), withdrawn: true);
        Click(section, "Save");

        section.WaitForAssertion(() => Assert.Equal([opened], _persons.SentVersions));
    }

    public void Dispose() => _context.Dispose();

    private sealed class FakePersons : IReportPersonService
    {
        public ReportPersonsDto Data { get; set; } = new([], []);
        public List<Guid?> SentVersions { get; } = [];

        public Task<ReportPersonsDto> GetAsync(string ownerType, Guid ownerId) => Task.FromResult(Data);

        public Task<Guid> UpdateAsync(Guid involvementId, Guid roleId, bool? statementTaken, int? estimatedAgeLow, int? estimatedAgeHigh,
            string? descriptionAtTime, Guid? expectedIncidentVersion = null)
        {
            SentVersions.Add(expectedIncidentVersion);
            return Task.FromResult(involvementId);
        }

        public Task<Guid> AddAsync(string ownerType, Guid ownerId, Guid nameId, Guid roleId, DateTime? involvedOn) => throw new NotSupportedException();
        public Task RefreshAsync(Guid involvementId) => throw new NotSupportedException();
        public Task RemoveAsync(Guid involvementId) => throw new NotSupportedException();
    }

    /// <summary>The role picklist the row's select reads: empty, so the row keeps the role it has.</summary>
    public class NoPicklistItems : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IPicklistService.GetItemsAsync)
                ? Task.FromResult<IReadOnlyList<PicklistItemDto>>([])
                : throw new NotSupportedException($"{targetMethod?.Name} is not used by these tests.");
    }
}
