using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.DTOs;
using Modules.Records.UI.Components;
using Modules.Records.UI.Helpers;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Accessibility;

/// <summary>
/// Renders the shared form components to HTML and checks the accessible names, ids and error
/// associations they give every form that uses them (issue #132).
/// </summary>
public sealed class SharedFormComponentAccessibilityTests
{
    [Fact]
    public async Task PicklistSelect_PutsTheIdOnTheSelect_AndPassesOtherAttributesThrough()
    {
        var html = await RenderAsync<PicklistSelect>(new()
        {
            [nameof(PicklistSelect.PicklistType)] = "Sex",
            [nameof(PicklistSelect.Id)] = "name-sex",
            ["aria-label"] = "Sex of the person",
        });

        var select = Tag(html, "select");
        Assert.Equal("name-sex", Attr(select, "id"));
        Assert.Equal("Sex of the person", Attr(select, "aria-label"));
        Assert.Null(Attr(select, "aria-invalid"));
        Assert.Null(Attr(select, "aria-required"));
    }

    [Fact]
    public async Task PicklistSelect_Required_AndEmpty_IsInvalid_AndDescribedByItsError()
    {
        var html = await RenderAsync<PicklistSelect>(new()
        {
            [nameof(PicklistSelect.PicklistType)] = "Sex",
            [nameof(PicklistSelect.Id)] = "name-sex",
            [nameof(PicklistSelect.IsRequired)] = true,
        });

        var select = Tag(html, "select");
        Assert.Equal("true", Attr(select, "aria-required"));
        Assert.Equal("true", Attr(select, "aria-invalid"));
        Assert.Equal("name-sex-error", Attr(select, "aria-describedby"));
        Assert.Matches(@"<div class=""invalid-feedback"" id=""name-sex-error"">This field is required\.</div>", html);
    }

    [Fact]
    public async Task PicklistSelect_Required_WithAValue_IsNotInvalid()
    {
        var html = await RenderAsync<PicklistSelect>(new()
        {
            [nameof(PicklistSelect.PicklistType)] = "Sex",
            [nameof(PicklistSelect.Id)] = "name-sex",
            [nameof(PicklistSelect.IsRequired)] = true,
            [nameof(PicklistSelect.Value)] = FakePicklistService.Male,
        });

        var select = Tag(html, "select");
        Assert.Equal("true", Attr(select, "aria-required"));
        Assert.Null(Attr(select, "aria-invalid"));
        Assert.Null(Attr(select, "aria-describedby"));
        Assert.DoesNotContain("invalid-feedback", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PicklistSelect_WithoutAnId_StillGivesItsErrorAUniqueId()
    {
        var parameters = new Dictionary<string, object?>
        {
            [nameof(PicklistSelect.PicklistType)] = "Sex",
            [nameof(PicklistSelect.IsRequired)] = true,
        };
        var first = Attr(Tag(await RenderAsync<PicklistSelect>(parameters), "select"), "aria-describedby");
        var second = Attr(Tag(await RenderAsync<PicklistSelect>(parameters), "select"), "aria-describedby");

        Assert.StartsWith("picklist-", first);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task StateSelect_ForwardsItsIdToTheSelect()
    {
        var html = await RenderAsync<StateSelect>(new() { [nameof(StateSelect.Id)] = "dl-state" });

        Assert.Equal("dl-state", Attr(Tag(html, "select"), "id"));
    }

    [Fact]
    public async Task PhoneNumberField_LabelNamesTheNumber_AndTheExtensionIsNamedToo()
    {
        var html = await RenderAsync<PhoneNumberField>(new()
        {
            [nameof(PhoneNumberField.Label)] = "Primary Phone",
            [nameof(PhoneNumberField.ModifyMode)] = true,
        });

        var labelFor = Attr(Tag(html, "label"), "for");
        var inputs = Tags(html, "input").ToList();
        Assert.Equal(2, inputs.Count);
        Assert.False(string.IsNullOrEmpty(labelFor));
        Assert.Equal(labelFor, Attr(inputs[0], "id"));
        Assert.Equal("Primary Phone extension", Attr(inputs[1], "aria-label"));
        Assert.NotEqual(Attr(inputs[0], "id"), Attr(inputs[1], "id"));
    }

    [Fact]
    public async Task PhoneNumberField_TwoInstances_GetDifferentIds()
    {
        var parameters = new Dictionary<string, object?>
        {
            [nameof(PhoneNumberField.Label)] = "Phone",
            [nameof(PhoneNumberField.ModifyMode)] = true,
        };

        var first = Attr(Tag(await RenderAsync<PhoneNumberField>(parameters), "label"), "for");
        var second = Attr(Tag(await RenderAsync<PhoneNumberField>(parameters), "label"), "for");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task PhoneNumberField_ReadOnly_HasNoDanglingLabelTarget()
    {
        var html = await RenderAsync<PhoneNumberField>(new()
        {
            [nameof(PhoneNumberField.Label)] = "Primary Phone",
            [nameof(PhoneNumberField.ModifyMode)] = false,
            [nameof(PhoneNumberField.Number)] = "(555) 555-0100",
        });

        Assert.Null(Attr(Tag(html, "label"), "for"));
        Assert.Empty(Tags(html, "input"));
    }

    [Fact]
    public async Task SsnField_WithAnId_IsNamedByItsLabel()
    {
        var html = await RenderAsync<SsnField>(new()
        {
            [nameof(SsnField.Editable)] = true,
            [nameof(SsnField.Id)] = "name-ssn",
        });

        var input = Tag(html, "input");
        Assert.Equal("name-ssn", Attr(input, "id"));
        Assert.Null(Attr(input, "aria-label"));
    }

    [Fact]
    public async Task SsnField_WithoutAnId_NamesItself()
    {
        var html = await RenderAsync<SsnField>(new() { [nameof(SsnField.Editable)] = true });

        Assert.Equal("SSN", Attr(Tag(html, "input"), "aria-label"));
    }

    [Fact]
    public async Task SsnField_StoredValue_UsesTextNotAProhibitedAriaLabel_AndTheButtonSaysWhatItReplaces()
    {
        var html = await RenderAsync<SsnField>(new()
        {
            [nameof(SsnField.Editable)] = true,
            [nameof(SsnField.Value)] = "123-45-6789",
        });

        Assert.DoesNotContain("aria-label", html, StringComparison.Ordinal);
        Assert.DoesNotContain("6789\"", html, StringComparison.Ordinal);
        Assert.Contains("***-**-6789", html, StringComparison.Ordinal);
        Assert.Matches(@"<button[^>]*>Replace<span class=""visually-hidden""> SSN</span></button>", html);
    }

    [Fact]
    public async Task FormField_AnnouncesRequiredAsAWord()
    {
        var html = await RenderAsync<FormField>(new()
        {
            [nameof(FormField.Label)] = "Last Name",
            [nameof(FormField.For)] = "name-last",
            [nameof(FormField.Required)] = true,
        });

        Assert.Equal("name-last", Attr(Tag(html, "label"), "for"));
        Assert.Contains(@"<span class=""ar-required"" title=""Required"" aria-hidden=""true"">*</span>", html, StringComparison.Ordinal);
        Assert.Contains(@"<span class=""visually-hidden"">(required)</span>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MugshotThumbnail_Placeholder_IsAnImageWithAName()
    {
        var html = await RenderAsync<MugshotThumbnail>(new() { [nameof(MugshotThumbnail.Alt)] = "Primary mugshot for arrest record 10000" });

        var placeholder = Regex.Match(html, @"<div class=""mugshot-thumb-placeholder""[^>]*>").Value;
        Assert.Equal("img", Attr(placeholder, "role"));
        Assert.Equal("Primary mugshot for arrest record 10000", Attr(placeholder, "aria-label"));
    }

    [Fact]
    public async Task SortableColumnHeader_NameContainsTheVisibleShortLabel()
    {
        var html = await RenderAsync<SortableColumnHeader>(new()
        {
            [nameof(SortableColumnHeader.ColumnKey)] = "num",
            [nameof(SortableColumnHeader.Label)] = "Arrest #",
            [nameof(SortableColumnHeader.MobileLabel)] = "#",
        });

        var button = Tag(html, "button");
        Assert.Null(Attr(button, "aria-label"));
        Assert.Contains(@"<span class=""sortable-column-header-full"">Arrest #</span>", html, StringComparison.Ordinal);
        Assert.Contains(@"<span class=""sortable-column-header-short"" aria-hidden=""true"">#</span>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ElementIds_KeepThePrefix_AndDiffer()
    {
        var a = ElementIds.New("name-search");
        var b = ElementIds.New("name-search");

        Assert.Matches("^name-search-[0-9a-f]{8}$", a);
        Assert.NotEqual(a, b);
        Assert.Throws<ArgumentException>(() => ElementIds.New(" "));
    }

    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?> parameters) where TComponent : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IPicklistService, FakePicklistService>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters));
            return output.ToHtmlString();
        });
    }

    private static string Tag(string html, string name) =>
        Regex.Match(html, $@"<{name}\b[^>]*>").Value is { Length: > 0 } tag ? tag : throw new Xunit.Sdk.XunitException($"No <{name}> in: {html}");

    private static IEnumerable<string> Tags(string html, string name) =>
        Regex.Matches(html, $@"<{name}\b[^>]*>").Select(m => m.Value);

    private static string? Attr(string tag, string name)
    {
        var m = Regex.Match(tag, $@"\s{Regex.Escape(name)}=""(?<v>[^""]*)""");
        return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups["v"].Value) : null;
    }

    private sealed class FakePicklistService : IPicklistService
    {
        public static readonly Guid Male = Guid.Parse("8ed9ec4c-0789-43dc-9820-2f5f64d0df29");

        public Task<IReadOnlyList<PicklistItemDto>> GetItemsAsync(string picklistType, bool activeOnly = true) =>
            Task.FromResult<IReadOnlyList<PicklistItemDto>>(
            [
                new(Male, Guid.Empty, Guid.Empty, picklistType, "M", "Male", 1, true, true),
                new(Guid.NewGuid(), Guid.Empty, Guid.Empty, picklistType, "F", "Female", 2, true, true),
            ]);

        public Task<Dictionary<Guid, string>> GetItemsByIdsAsync(IReadOnlyList<Guid> ids) => throw new NotSupportedException();
        public Task<PicklistSettingDto?> GetSettingAsync(string picklistType) => throw new NotSupportedException();
        public Task SetSettingAsync(string picklistType, bool isRequired) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetPicklistTypesAsync() => throw new NotSupportedException();
        public Task<Guid> CreateItemAsync(string picklistType, string value, string label, int sortOrder) => throw new NotSupportedException();
        public Task UpdateItemAsync(Guid itemId, string label, int sortOrder) => throw new NotSupportedException();
        public Task DeactivateItemAsync(Guid itemId) => throw new NotSupportedException();
        public Task ActivateItemAsync(Guid itemId) => throw new NotSupportedException();
        public Task<Modules.Records.Application.Picklists.Commands.ImportNcicCodeTable.NcicCodeTableImportResult> ImportNcicCodeTableAsync(string picklistType) => throw new NotSupportedException();
    }
}
