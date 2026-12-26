using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Attachments;

/// <summary>
/// Where the record file store keeps the files that no record names (roadmap 1.8, D15): <c>quarantine/leftover/</c> and then the
/// key the file had, so what is set aside can be found, and put back, by the key a record or a court order's journal gives it.
/// </summary>
/// <remarks>
/// Leftovers have a folder of their own. What is set aside for another reason, such as a scanner's finding (roadmap 1.6 PR 6),
/// goes beside it and never in it: a record still names such a file, and <see cref="AttachmentOrphanSweeper"/> would put it back.
/// </remarks>
internal static class RecordFileQuarantine
{
    /// <summary>The beginning of the key of every file set aside because no record names it.</summary>
    public const string Leftovers = "quarantine/leftover/";

    /// <summary>The key a leftover file is set aside under.</summary>
    public static string LeftoverKeyOf(string key) => Leftovers + key;

    /// <summary>The key a file that was set aside had before.</summary>
    public static string KeyBefore(string leftoverKey) => leftoverKey[Leftovers.Length..];

    /// <summary>
    /// Deletes a file that has to be gone for good, in its place or set aside. For a court order (roadmap 1.20): a file it removes can
    /// have been set aside before, after a restore that brought back the file and not its row. In this order, so that one the
    /// sweeper is setting aside at this moment is met in one place or the other.
    /// </summary>
    public static async Task DeleteWhereverAsync(this IRecordFileStore store, string key, CancellationToken cancellationToken)
    {
        await store.DeleteAsync(key, cancellationToken);
        await store.DeleteAsync(LeftoverKeyOf(key), cancellationToken);
    }

    /// <summary>
    /// Whether the store has the file, in its place or set aside. Its place is looked at twice, since the sweeper can move the file
    /// either way between two looks.
    /// </summary>
    public static async Task<bool> HoldsAnywhereAsync(this IRecordFileStore store, string key, CancellationToken cancellationToken)
    {
        foreach (var place in new[] { key, LeftoverKeyOf(key), key })
        {
            var file = await store.OpenReadAsync(place, cancellationToken);
            if (file is null)
                continue;
            await file.DisposeAsync();
            return true;
        }
        return false;
    }
}
