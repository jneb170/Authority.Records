namespace Modules.Records.UI.Helpers;

/// <summary>
/// The not-found state of a record page (issue #129): an incident, arrest, citation, name, location or case
/// whose record number doesn't resolve. Shared by <c>Components/RecordNotFound.razor</c>,
/// <c>Pages/NotFound.razor</c> and <c>Pages/Error.cshtml</c>, so all say the same thing. A missing record and one in another agency read the
/// same: the message never confirms that a record exists somewhere the user can't see.
/// </summary>
/// <remarks>
/// On a full page load the component marks the prerendered response 404. Blazor then drops the page body and
/// Program.cs re-executes the request to the not-found page (Pages/NotFound.razor); <see cref="Attach"/> leaves
/// this content on the request so it shows the record's message rather than the generic "Page not found".
/// Interactive navigation has no response to change, so the component shows the same content in place.
/// </remarks>
/// <param name="RecordType">Capitalised, for the heading: "Incident".</param>
/// <param name="RecordNumber">The number from the URL, when there is one.</param>
/// <param name="ListUrl">The record type's list, for the button; null sends the user to the dashboard.</param>
/// <param name="ListLabel">The list as words, lower case: "incidents".</param>
public sealed record RecordNotFoundText(string RecordType, long? RecordNumber, string? ListUrl, string? ListLabel)
{
    private const string ItemsKey = "Authority.Records.RecordNotFound";

    public string Title => $"{RecordType} not found";

    public string Message => RecordNumber is { } number
        ? $"{RecordType} #{number} doesn't exist, or you don't have access to it. Check the number, or find the record from the list."
        : $"This {RecordType.ToLowerInvariant()} doesn't exist, or you don't have access to it.";

    public string ButtonUrl => string.IsNullOrWhiteSpace(ListUrl) ? "/" : ListUrl;

    public string ButtonText => string.IsNullOrWhiteSpace(ListUrl) ? "Back to the dashboard" : $"Back to {ListLabel ?? "the list"}";

    /// <summary>Leaves this content on the request for the re-executed error page.</summary>
    public void Attach(HttpContext httpContext) => httpContext.Items[ItemsKey] = this;

    /// <summary>The content a record page attached to this request, if any.</summary>
    public static RecordNotFoundText? From(HttpContext httpContext)
        => httpContext.Items.TryGetValue(ItemsKey, out var value) ? value as RecordNotFoundText : null;
}
