using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Printing;

/// <summary>Minimal hand-built stubs — the builder only calls a few methods on each service. Everything
/// else throws so an accidental new dependency surfaces loudly in tests.</summary>
internal sealed class FakeCitationService : ICitationService
{
    private readonly CitationDto? _citation;
    private readonly IReadOnlyList<CitationIssueProblem> _issueProblems;
    private readonly CitationChargeStatuteDto? _chargeStatute;
    public FakeCitationService(CitationDto? citation, IReadOnlyList<CitationIssueProblem>? issueProblems = null, CitationChargeStatuteDto? chargeStatute = null)
    {
        _citation = citation;
        _issueProblems = issueProblems ?? [];
        _chargeStatute = chargeStatute;
    }

    public Task<CitationChargeStatuteDto?> GetChargeStatuteAsync(Guid id) => Task.FromResult(_chargeStatute);
    public Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.CitationPrintNoticesDto Notices { get; init; } =
        Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.CitationPrintNoticesDto.None;
    public Task<Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.CitationPrintNoticesDto> GetPrintNoticesAsync() => Task.FromResult(Notices);

    public Task<IReadOnlyList<CitationIssueProblem>?> GetIssueProblemsAsync(Guid id)
        => Task.FromResult<IReadOnlyList<CitationIssueProblem>?>(_citation is null ? null : _issueProblems);

    public Task<CitationDto?> GetByRecordNumberAsync(long recordNumber) => Task.FromResult(_citation);
}

internal sealed class FakePicklistService : IPicklistService
{
    private readonly Dictionary<Guid, string> _labels;
    private readonly Dictionary<Guid, string> _codes;
    public FakePicklistService(Dictionary<Guid, string> labels, Dictionary<Guid, string>? codes = null)
    {
        _labels = labels;
        _codes = codes ?? new();
    }

    public Task<Dictionary<Guid, string>> GetItemsByIdsAsync(IReadOnlyList<Guid> ids)
        => Task.FromResult(ids.Where(_labels.ContainsKey).ToDictionary(id => id, id => _labels[id]));

    public Task<Dictionary<Guid, string>> GetItemCodesByIdsAsync(IReadOnlyList<Guid> ids)
        => Task.FromResult(ids.Where(_codes.ContainsKey).ToDictionary(id => id, id => _codes[id]));

    public Task<IReadOnlyList<PicklistItemDto>> GetItemsAsync(string picklistType, bool activeOnly = true) => throw new NotImplementedException();
    public Task<Guid> CreateItemAsync(string picklistType, string value, string label, int sortOrder) => throw new NotImplementedException();
}

internal sealed class FakeAgencyConfigurationService : IAgencyConfigurationService
{
    private readonly Dictionary<string, string> _values;
    public FakeAgencyConfigurationService(Dictionary<string, string>? values = null) => _values = values ?? new();

    public Task<AgencyConfigurationDto?> GetAsync(string key) => Task.FromResult(
        _values.TryGetValue(key, out var value)
            ? new AgencyConfigurationDto(Guid.NewGuid(), key, value, null)
            : null);

    public Task<IReadOnlyList<AgencyConfigurationDto>> GetAllAsync() => throw new NotImplementedException();
    public Task SetAsync(string key, string value, bool confirmRestrictedAccess = false) => throw new NotImplementedException();
    public Task DeleteAsync(string key) => throw new NotImplementedException();
    public Task<Modules.Records.Application.Configurations.Queries.GetAgencySettings.AgencySettingsView> GetSettingsAsync() => throw new NotImplementedException();
    public Task ResetAsync(string key, bool confirmRestrictedAccess = false) => throw new NotImplementedException();
    public Task<Modules.Records.Application.Configurations.Transfer.AgencyConfigurationDocument> ExportAsync() => throw new NotImplementedException();
    public Task<Modules.Records.Application.Configurations.Transfer.ConfigurationImportPreview> PreviewImportAsync(
        Modules.Records.Application.Configurations.Transfer.AgencyConfigurationDocument document, bool changeStateAndTimeZone) => throw new NotImplementedException();
    public Task<Modules.Records.Application.Configurations.Transfer.ConfigurationImportResult> ImportAsync(
        Modules.Records.Application.Configurations.Transfer.AgencyConfigurationDocument document, string baseFingerprint, bool changeStateAndTimeZone) => throw new NotImplementedException();
}

internal sealed class FakeLocationService : ILocationService
{
    private readonly Dictionary<Guid, LocationDto> _locations;
    public FakeLocationService(Dictionary<Guid, LocationDto>? locations = null) => _locations = locations ?? new();

    public Task<LocationDto?> GetByIdAsync(Guid id) => Task.FromResult(_locations.GetValueOrDefault(id));
}
