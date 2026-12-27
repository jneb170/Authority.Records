using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.SearchEntries;

/// <summary>
/// The change rows of an agency's shorthand and of the charges it moved up, which raise no event: written in the save that
/// makes the change, by the Charges page and by a configuration file alike. Each says what the words found before and find now,
/// since a line taken off is deleted and nothing else keeps what it was. Words, sections and names are kept as typed text is.
/// </summary>
internal sealed class ChargeSearchChangeRows(ITenantProvider tenant, IAuditIdentifierTokenizer tokenizer)
{
    public const string EventType = "ChargeSearchListChanged";

    /// <summary>As much of the finds as a row's message has room for; the payload keeps them all.</summary>
    private const int MaxFindsInMessage = 160;

    /// <summary>What a shorthand line was, taken before it is changed.</summary>
    public readonly record struct Before(IReadOnlyList<string> Finds, bool IsEnabled)
    {
        public static Before Of(ChargeSearchEntry line) => new(FindsOf(line), line.IsEnabled);
    }

    public AuditLogReadModel Added(ChargeSearchEntry line) => line.Kind == ChargeSearchEntryKind.Shorthand
        ? Row(line, "Created", $"Charge shorthand \"{Kept(line.Words)}\" added: {Says(FindsOf(line), line.IsEnabled)}.",
            new { Words = Kept(line.Words), Finds = Kept(FindsOf(line)), line.IsEnabled })
        : Row(line, "Created", $"Charge \"{Kept(line.OffenseName)}\" moved up the pickers, place {line.Place}.", Moved(line));

    public AuditLogReadModel Changed(ChargeSearchEntry line, Before before) =>
        Row(line, "Updated",
            $"Charge shorthand \"{Kept(line.Words)}\" changed: {Says(FindsOf(line), line.IsEnabled)}; it was: {Says(before.Finds, before.IsEnabled)}.",
            new
            {
                Words = Kept(line.Words), Finds = Kept(FindsOf(line)), line.IsEnabled,
                PreviousFinds = Kept(before.Finds), PreviousIsEnabled = before.IsEnabled,
            });

    public AuditLogReadModel Removed(ChargeSearchEntry line) => line.Kind == ChargeSearchEntryKind.Shorthand
        ? Row(line, "Deleted", $"Charge shorthand \"{Kept(line.Words)}\" removed. It was: {Says(FindsOf(line), line.IsEnabled)}.",
            new { Words = Kept(line.Words), Finds = Kept(FindsOf(line)), line.IsEnabled })
        : Row(line, "Deleted", $"Charge \"{Kept(line.OffenseName)}\" no longer moved up the pickers.", Moved(line));

    /// <summary>A charge moved up whose own row was renamed or given another statute or code.</summary>
    public AuditLogReadModel Followed(ChargeSearchEntry line, string previousName) =>
        Row(line, "Updated", $"Charge \"{Kept(line.OffenseName)}\" stays moved up the pickers; it was \"{Kept(previousName)}\".",
            new { Charge = Moved(line), PreviousOffenseName = Kept(previousName) });

    /// <param name="inOrder">Every charge moved up, first place first.</param>
    public AuditLogReadModel Ordered(IReadOnlyList<ChargeSearchEntry> inOrder) =>
        Row(inOrder[0], "Updated", $"The order of the {inOrder.Count} charges moved up the pickers changed.",
            new { Order = inOrder.Select(Moved).ToList() });

    private object Moved(ChargeSearchEntry line) => new
    {
        OffenseName = Kept(line.OffenseName), line.StateCode, line.StatuteCode,
        StatuteCitation = line.StatuteCitation is null ? null : Kept(line.StatuteCitation), line.Place,
    };

    private static IReadOnlyList<string> FindsOf(ChargeSearchEntry line) => line.FindList.Select(f => f.ToString()).ToList();

    private string Says(IReadOnlyList<string> finds, bool isEnabled)
    {
        if (finds.Count == 0)
            return "switched off";
        // Whole finds only: a cut through one would say another section.
        var shown = new List<string>();
        foreach (var find in Kept(finds))
        {
            if (shown.Count > 0 && shown.Sum(f => f.Length + 2) + find.Length > MaxFindsInMessage)
                break;
            shown.Add(find);
        }
        var rest = finds.Count - shown.Count;
        return $"finds {string.Join(", ", shown)}{(rest > 0 ? $" and {rest} more" : "")}{(isEnabled ? "" : ", switched off")}";
    }

    private string Kept(string text) => AuditCriteria.ScrubFreeText(text, tokenizer);

    private IReadOnlyList<string> Kept(IReadOnlyList<string> texts) => texts.Select(Kept).ToList();

    private AuditLogReadModel Row(ChargeSearchEntry line, string action, string message, object payload) =>
        AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: EventType,
            severity: "Information",
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: line.JurisdictionId,
            aggregateId: line.Id,
            aggregateVersion: 0,
            recordType: AuditSubjects.ChargeSearchEntry,
            actionType: action,
            userId: AuditActor.Of(tenant).UserId,
            message: message,
            payload: JsonSerializer.Serialize(payload),
            agencyId: line.AgencyId);
}

internal static class ChargeSearchSaves
{
    /// <summary>
    /// Saves a new line of the agency's. Two administrators who add the same one at the same moment both pass the check for it:
    /// the later save meets the unique index, and is refused as if it had come after, not failed.
    /// </summary>
    public static async Task SaveNewAsync(
        IApplicationDbContext db, ChargeSearchEntry line, string alreadyThere, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Read afresh: this context still holds the line it could not add.
            if (await db.ChargeSearchEntries.AsNoTracking().AnyAsync(
                    e => e.AgencyId == line.AgencyId && e.Kind == line.Kind && e.Key == line.Key && e.Id != line.Id, cancellationToken))
                throw new InvalidOperationException(alreadyThere, ex);
            throw;
        }
    }
}
