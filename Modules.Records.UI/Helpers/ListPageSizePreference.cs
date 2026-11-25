using System.Globalization;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.UI.Helpers;

/// <summary>
/// Remembers the rows-per-page a user picked on a records list, in their browser's localStorage
/// (issue #130: a per-user choice in the browser, not an agency setting). The key names the list
/// and the user, so people who share a patrol car's browser each keep their own choice. A stored
/// value is only trusted if it is one of the sizes the list offers; anything else falls back to
/// the default.
/// </summary>
public static class ListPageSizePreference
{
    private const string KeyPrefix = "ar.list-page-size";

    /// <summary>The localStorage key for one list and one user.</summary>
    /// <param name="listKey">A short, stable name for the list, such as "incidents".</param>
    /// <param name="userId">The signed-in user's id, or null when unknown.</param>
    public static string StorageKey(string listKey, string? userId) =>
        string.IsNullOrWhiteSpace(userId)
            ? $"{KeyPrefix}.{listKey}"
            : $"{KeyPrefix}.{listKey}.{userId}";

    /// <summary>
    /// The page size a stored value names, or null when it is missing, not a whole number, or
    /// not one of <see cref="ListPaging.PageSizeOptions"/>.
    /// </summary>
    public static int? Parse(string? stored) =>
        int.TryParse(stored?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var size) && IsAllowed(size)
            ? size
            : null;

    /// <summary>The text stored for a page size.</summary>
    public static string Format(int size) => size.ToString(CultureInfo.InvariantCulture);

    /// <summary>Whether the lists offer this page size.</summary>
    public static bool IsAllowed(int size) => ListPaging.PageSizeOptions.Contains(size);
}
