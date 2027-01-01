using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Audit.Values;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Audit.Values;

/// <summary>
/// The old and new values of what a save changes (the 1.4 specification, "Old and new values"), read from EF Core's change tracker before the save is
/// written: what each row held when it was read, and what it holds now. How each field is written is <see cref="AuditFieldRules"/>'s.
/// </summary>
internal static class RecordValueCapture
{
    /// <summary>One changed row, as the entry about it lists it.</summary>
    /// <param name="AggregateIds">The aggregates an entry about it may be filed under, nearest first: itself, then what it belongs to.</param>
    /// <param name="AgencyId">The agency whose row it is; null for a shared index's, or a part that names none.</param>
    /// <param name="IsSetting">It is something an agency or the region set up, about nobody.</param>
    /// <param name="Kind">The type of the row.</param>
    /// <param name="Record">What it is, or is part of, as <c>Type:id</c>.</param>
    /// <param name="Json">What the entry lists.</param>
    internal sealed record Change(IReadOnlyList<Guid> AggregateIds, Guid? AgencyId, bool IsSetting, string Kind, string Record, JsonObject Json);

    private static readonly AsyncLocal<bool> Withheld = new();

    /// <summary>
    /// No values are kept of what is saved until the result is disposed of. For the work on court orders that no request waits for: an order carried out
    /// again after a restore takes values away or puts them back, and its own entries say what was done. A request that carries one out says it of its own
    /// context (<c>AppDbContext.KeepsNoValues</c>).
    /// </summary>
    internal static IDisposable Suppress()
    {
        var before = Withheld.Value;
        Withheld.Value = true;
        return new Restored(before);
    }

    /// <summary>Whether <see cref="Suppress"/> is in force here.</summary>
    internal static bool IsSuppressed => Withheld.Value;

    private sealed class Restored(bool before) : IDisposable
    {
        public void Dispose() => Withheld.Value = before;
    }

    /// <summary>What the save of <paramref name="tracker"/> changes, by row.</summary>
    internal static List<Change> Of(ChangeTracker tracker, IAuditIdentifierTokenizer tokenizer)
    {
        if (Withheld.Value)
            return [];
        var tracked = tracker.Entries().ToList();
        var touched = tracked.Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        // A save that changes a court order may put back or take over what was kept of a name: the order's entries say so, and quote nothing.
        if (touched.Exists(e => e.Entity is CourtOrder || e.Metadata.IsOwned() && RootTypeOf(e.Metadata) == typeof(CourtOrder)))
            return [];

        var owned = new Lazy<Dictionary<string, EntityEntry>>(() => ByKey(tracked));
        var rows = new List<Row>();
        foreach (var entry in touched)
        {
            var root = entry;
            while (root is not null && root.Metadata.FindOwnership() is { } ownership)
                root = owned.Value.GetValueOrDefault(KeyOf(ownership.PrincipalEntityType, ownership.Properties.Select(p => entry == root ? Held(entry, p) : Held(root, p))));
            if (root is null || AuditValueCatalog.LeftParts.Contains(entry.Metadata.ClrType) || AuditValueCatalog.RuleOf(root.Metadata.ClrType) is not { Class: not AuditValueClass.Left } rule)
                continue;
            // What a new record was first entered with is on the record, and its first change keeps it as the old value.
            if (root.State == EntityState.Added && (rule.Class != AuditValueClass.Part || entry != root && entry.State != EntityState.Added))
                continue;
            if (RowOf(entry, root, rule, tokenizer) is { } row)
                rows.Add(row);
        }

        // An owned part put back as it was (a list cleared and filled again) is no change, and one replaced in its place is one change.
        foreach (var same in rows.Where(r => r.Act is Added or Removed).GroupBy(r => r.Place).Where(g => g.Count() > 1).ToList())
        {
            foreach (var added in same.Where(r => r.Act == Added).ToList())
            {
                var removed = same.FirstOrDefault(r => r.Act == Removed && rows.Contains(r) && (r.Id == added.Id || r.Same(added)));
                if (removed is null)
                    continue;
                rows.Remove(removed);
                rows.Remove(added);
                if (!removed.Same(added))
                    rows.Add(removed.ReplacedBy(added));
            }
        }

        // Parts entered with the record they belong to are what it was first entered with, too.
        var entered = touched.Where(e => e.State == EntityState.Added && AuditValueCatalog.RuleOf(e.Metadata.ClrType)?.Class == AuditValueClass.Record)
            .Select(e => $"{e.Metadata.ClrType.Name}:{IdOf(e)}").ToHashSet(StringComparer.Ordinal);
        return [.. rows.Where(r => r.Act != Added || !r.Of.Any(entered.Contains)).Select(r => r.Listed())];
    }

    /// <summary>The entries that say only who holds a record's lock: what is saved with one is not its doing.</summary>
    private static readonly string[] LockActions = ["LockAcquired", "LockReleased", "LockOverridden"];

    /// <summary>
    /// Puts each change on the entry of this save that is about it: the first about the row itself, or else about what it belongs to, or else the save's
    /// first. Never on an entry of another agency's trail, or of every agency's, where the row is one agency's. What has no entry to go on is returned.
    /// </summary>
    internal static List<Change> Keep(IReadOnlyList<Change> changes, IReadOnlyList<(IDomainEvent Event, AuditLogReadModel Row)> entries)
    {
        var without = new List<Change>();
        var kept = new Dictionary<AuditLogReadModel, List<JsonObject>>(ReferenceEqualityComparer.Instance);
        foreach (var change in changes)
        {
            var may = entries.Where(e => !LockActions.Contains(e.Row.ActionType)
                                         && (change.IsSetting || change.AgencyId is null || e.Row.AgencyId == change.AgencyId)).ToList();
            var row = change.AggregateIds.Select(id => may.FirstOrDefault(e => e.Event.AggregateId == id).Row).FirstOrDefault(r => r is not null)
                      ?? may.FirstOrDefault().Row;
            if (row is null)
                without.Add(change);
            else if (kept.TryGetValue(row, out var list))
                list.Add(change.Json);
            else
                kept[row] = [change.Json];
        }
        foreach (var (row, list) in kept)
            row.KeepValues(list);
        return without;
    }

    /// <summary>The <c>EventType</c> of an entry that holds only values.</summary>
    internal const string EntryEventType = "RecordChanged";

    /// <summary>
    /// The entries of changes that no event tells of (an affidavit's choices, the steps of the Records check): one a record, in the save that makes them, so
    /// that they cannot be lost apart from it. The request's own entry says what was asked, and is written as well.
    /// </summary>
    internal static IEnumerable<AuditLogReadModel> EntriesOf(IEnumerable<Change> changes, Guid jurisdictionId, Guid? agencyId, Guid? userId)
    {
        foreach (var ofOne in changes.GroupBy(c => (c.Record, AgencyId: c.AgencyId ?? agencyId)))
        {
            var (type, id) = (ofOne.Key.Record[..ofOne.Key.Record.IndexOf(':')], ofOne.Key.Record[(ofOne.Key.Record.IndexOf(':') + 1)..]);
            var recordId = Guid.TryParse(id, out var parsed) ? parsed : Guid.Empty;
            var row = AuditLogReadModel.Create(
                id: Guid.NewGuid(),
                eventId: Guid.NewGuid(),
                eventType: EntryEventType,
                severity: "Information",
                occurredOnUtc: DateTime.UtcNow,
                jurisdictionId: jurisdictionId,
                aggregateId: recordId,
                aggregateVersion: 0,
                recordType: type,
                actionType: "Updated",
                userId: userId,
                message: $"{RestrictableRecordTypes.Title(type)} changed.",
                payload: new JsonObject { [$"{type}Id"] = id }.ToJsonString(),
                agencyId: ofOne.Key.AgencyId);
            row.KeepValues([.. ofOne.Select(c => c.Json)]);
            yield return row;
        }
    }

    private const string Added = "Added";
    private const string Changed = "Changed";
    private const string Removed = "Removed";

    /// <param name="Field">Its name on the row.</param>
    /// <param name="Old">What is written of the old value.</param>
    /// <param name="New">What is written of the new value.</param>
    /// <param name="Text">Of a long text, what was left out.</param>
    private sealed record Field(string Name, JsonNode? Old, JsonNode? New, AuditTextChange? Text = null)
    {
        public JsonObject Listed(string act)
        {
            var listed = new JsonObject { ["Field"] = Name };
            if (act != Added)
                listed["Old"] = Old?.DeepClone();
            if (act != Removed)
                listed["New"] = New?.DeepClone();
            if (Text is { OldLength: { } old })
                listed["OldLength"] = old;
            if (Text is { NewLength: { } now })
                listed["NewLength"] = now;
            if (Text is { Cut: true })
                listed["Cut"] = true;
            return listed;
        }
    }

    private sealed record Row(
        string Entity, string Id, string Root, IReadOnlyList<string> Of, string Act, IReadOnlyList<Field> Fields, IReadOnlyList<Guid> AggregateIds, Guid? AgencyId,
        IReadOnlyList<string> From, IReadOnlyList<Guid> About, bool IsSetting)
    {
        /// <summary>The list it is one of: two rows of one place can be the same part, taken out and put back.</summary>
        public string Place => $"{Root}/{Entity}";

        private string Kind => Root[..Root.IndexOf(':')];

        public bool Same(Row other) => Values(this).SequenceEqual(Values(other), StringComparer.Ordinal);

        private static IEnumerable<string> Values(Row row) => row.Fields
            .Select(f => $"{f.Name}={(row.Act == Removed ? f.Old : f.New)?.ToJsonString()}").Order(StringComparer.Ordinal);

        public Row ReplacedBy(Row added)
        {
            var before = Fields.ToDictionary(f => f.Name);
            var after = added.Fields.ToDictionary(f => f.Name);
            var fields = before.Keys.Union(after.Keys)
                .Select(name => new Field(name, before.GetValueOrDefault(name)?.Old, after.GetValueOrDefault(name)?.New))
                .Where(f => !JsonNode.DeepEquals(f.Old, f.New)).ToList();
            return added with { Act = Changed, Fields = fields, From = [.. From.Union(added.From)], About = [.. About.Union(added.About)] };
        }

        public Change Listed()
        {
            var json = new JsonObject { ["Entity"] = Entity, ["Id"] = Id };
            if (Entity != Kind)
                json["In"] = Kind;
            json["Of"] = new JsonArray([.. Of.Select(o => (JsonNode?)o)]);
            json["Act"] = Act;
            if (From.Count > 0)
                json["From"] = new JsonArray([.. From.Select(o => (JsonNode?)o)]);
            if (About.Count > 0)
                json["About"] = new JsonArray([.. About.Select(o => (JsonNode?)o.ToString("D"))]);
            json["Fields"] = new JsonArray([.. Fields.Select(f => (JsonNode?)f.Listed(Act))]);
            return new Change(AggregateIds, AgencyId, IsSetting, Entity, Of.Count > 0 ? Of[0] : Root, json);
        }
    }

    private static Row? RowOf(EntityEntry entry, EntityEntry root, AuditValueRule rule, IAuditIdentifierTokenizer tokenizer)
    {
        var part = entry != root || rule.Class == AuditValueClass.Part;
        // A part taken off a report or a record stays in the database, marked: whoever reads the change is told what it was.
        var act = entry.State switch
        {
            EntityState.Added => Added,
            EntityState.Deleted => Removed,
            _ => part && IsTakenOff(entry) ? Removed : Changed,
        };
        var fields = new List<Field>();
        foreach (var property in entry.Metadata.GetProperties())
        {
            if (property.IsShadowProperty() || property.IsPrimaryKey() || property.GetContainingForeignKeys().Any(k => k.IsOwnership))
                continue;
            var treated = AuditFieldRules.RuleOf(entry.Metadata.ClrType, property.Name, property.ClrType);
            if (treated.Form == AuditFieldForm.Left || property.IsConcurrencyToken)
                continue;
            var value = entry.Property(property);
            var before = act == Added ? null : value.OriginalValue;
            var after = act == Removed ? null : value.CurrentValue;
            if (act == Changed
                    ? !value.IsModified || property.GetValueComparer().Equals(before, after) || (before is null or "" && after is null or "")
                    : IsNothing(before ?? after))
                continue;
            if (FieldOf(property, treated, before, after, act, tokenizer) is { } field)
                fields.Add(field);
        }
        if (fields.Count == 0 && act == Changed)
            return null;

        var rootId = IdOf(root);
        var owners = rule.Class == AuditValueClass.Part ? OwnersOf(root, rule).ToList() : [];
        var self = $"{root.Metadata.ClrType.Name}:{rootId}";
        return new Row(
            entry.Metadata.ClrType.Name, IdOf(entry), self,
            owners.Count > 0 ? [.. owners.Select(o => $"{o.Type}:{o.Id}")] : [self],
            act, fields,
            [.. new[] { Guid.TryParse(rootId, out var id) ? id : Guid.Empty }.Concat(owners.Select(o => o.Id)).Where(i => i != Guid.Empty).Distinct()],
            AgencyOf(root), [.. ReportsBehind(entry).Distinct()],
            [.. (part ? PeopleOn(entry) : []).Concat(entry != root && rule.Class == AuditValueClass.Part ? PeopleOn(root) : []).Distinct()
                .Where(id => !owners.Exists(o => o.Id == id))],
            rule.Class == AuditValueClass.Setting);
    }

    /// <summary>
    /// The person a part of a report is about (somebody on it, a victim of an offense), before and after, by their name record or their line on the report.
    /// It is never shown: a report's readers are not all told of everybody on it, and the change of an injury alone names nobody.
    /// </summary>
    private static IEnumerable<Guid> PeopleOn(EntityEntry entry)
    {
        foreach (var name in new[] { "NameId", "InvolvementId" })
        {
            if (entry.Metadata.FindProperty(name) is not { } property || AuditFieldRules.RuleOf(entry.Metadata.ClrType, name, property.ClrType).Form != AuditFieldForm.Key)
                continue;
            if (entry.Property(property).CurrentValue is Guid now && now != Guid.Empty)
                yield return now;
            if (entry.State != EntityState.Added && entry.Property(property).OriginalValue is Guid before && before != Guid.Empty)
                yield return before;
        }
    }

    /// <summary>
    /// The report a detail of a shared record was learned from (an alias from an arrest), before and after. It is never shown: the detail is closed to who may
    /// not open that report, and an order that removes the report finds this entry by it and empties it. So is an arrest or a citation that something was
    /// decided of on a report's release copy, though the change is of the decision's note alone: it can be sealed when the report is not (3.3, D25).
    /// </summary>
    private static IEnumerable<string> ReportsBehind(EntityEntry entry)
    {
        if (entry.Entity is ReleaseCopyDecision or ReleaseCopyConfirmation)
        {
            var key = entry.Entity is ReleaseCopyDecision decision ? decision.ElementKey : ((ReleaseCopyConfirmation)entry.Entity).Key;
            if (key.Split('.') is [var kind and ("arrest" or "citation"), var record, ..] && Guid.TryParse(record, out var about))
                yield return $"{(kind == "arrest" ? nameof(Arrest) : nameof(Citation))}:{about:D}";
            yield break;
        }
        if (entry.Metadata.FindProperty("SourceOwnerId") is not { } id || entry.Metadata.FindProperty("SourceOwnerType") is not { } type)
            yield break;
        if (entry.Property(id).CurrentValue is Guid now)
            yield return $"{entry.Property(type).CurrentValue}:{now}";
        if (entry.State != EntityState.Added && entry.Property(id).OriginalValue is Guid before)
            yield return $"{entry.Property(type).OriginalValue}:{before}";
    }

    private static readonly string[] TakenOff = ["RemovedAtUtc", "UnlinkedAtUtc"];

    private static bool IsTakenOff(EntityEntry entry) =>
        entry.Metadata.FindProperty("IsDeleted") is { } deleted && entry.Property(deleted) is { OriginalValue: false, CurrentValue: true }
        || TakenOff.Any(name => entry.Metadata.FindProperty(name) is { } stamp && entry.Property(stamp) is { OriginalValue: null, CurrentValue: not null });

    private static bool IsNothing(object? value) => value is null or "" or false;

    private static Field? FieldOf(IProperty property, AuditFieldRule rule, object? before, object? after, string act, IAuditIdentifierTokenizer tokenizer)
    {
        switch (rule.Form)
        {
            case AuditFieldForm.Text:
                var text = AuditValueText.Of(before as string, after as string, tokenizer);
                // Two texts that read alike once the numbers in them are gone differ in a number that has no token: said, without it.
                return text is null ? new(property.Name, AuditCriteria.Provided, AuditCriteria.Provided) : new(property.Name, text.Old, text.New, text);
            case AuditFieldForm.Number:
                return new(property.Name, Token(before), Token(after));
            case AuditFieldForm.Said:
                return new(property.Name, IsNothing(before) ? null : AuditCriteria.Provided, IsNothing(after) ? null : AuditCriteria.Provided);
            default:
                return new(property.Name, Plain(property, before), Plain(property, after));
        }

        JsonNode? Token(object? value) => IsNothing(value) ? null : AuditCriteria.MaskIdentifier(rule.Kind, value!, tokenizer);
    }

    private static JsonNode? Plain(IProperty property, object? value) => value switch
    {
        null => null,
        bool b => b,
        Guid id => id.ToString("D"),
        Enum e => e.ToString(),
        // The convention every DateTime keeps (DateTimeKindConvention): a name ending in Utc is an instant, any other a clock's time or a day.
        DateTime at => at.ToString("yyyy-MM-dd'T'HH:mm:ss.FFF", CultureInfo.InvariantCulture) + (property.Name.EndsWith("Utc", StringComparison.Ordinal) ? "Z" : ""),
        DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable number => JsonNode.Parse(number.ToString(null, CultureInfo.InvariantCulture) is var n && double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? n : "null"),
        _ => AuditCriteria.Provided,
    };

    private static IEnumerable<(string Type, Guid Id)> OwnersOf(EntityEntry root, AuditValueRule rule)
    {
        foreach (var owner in rule.Owners)
        {
            var (type, property) = owner == "Owner" ? (root.Property("OwnerType").CurrentValue as string ?? "", "OwnerId") : owner.Split(':') is [var t, var p] ? (t, p) : ("", owner);
            if (root.Property(property).CurrentValue is Guid id)
                yield return (type, id);
        }
    }

    /// <summary>Whose row it is, by the rule its entries are filed by (<c>AppDbContext.ResolveAuditAgencyId</c>): the shared indices are nobody's.</summary>
    private static Guid? AgencyOf(EntityEntry root) => root.Entity switch
    {
        PropertyItem { IsIdentifiable: false } item => item.AgencyId,
        Vehicle { IsIdentified: false } vehicle => vehicle.AgencyId,
        Name or Location or PropertyItem or Vehicle => null,
        IAgencyOwned owned when owned.AgencyId != Guid.Empty => owned.AgencyId,
        IAgencyAudited audited when audited.AgencyId != Guid.Empty => audited.AgencyId,
        _ => null,
    };

    private static object? Held(EntityEntry entry, IProperty property) =>
        entry.State == EntityState.Deleted ? entry.Property(property).OriginalValue : entry.Property(property).CurrentValue;

    private static string IdOf(EntityEntry entry) => entry.Metadata.FindPrimaryKey() is { } key
        ? key.Properties.FirstOrDefault(p => p.Name == "Id") is { } id ? $"{Held(entry, id)}" : string.Join('/', key.Properties.Select(p => $"{Held(entry, p)}"))
        : "";

    private static Type RootTypeOf(IEntityType type)
    {
        while (type.FindOwnership() is { } ownership)
            type = ownership.PrincipalEntityType;
        return type.ClrType;
    }

    private static string KeyOf(IEntityType type, IEnumerable<object?> values) => $"{type.Name}|{string.Join('/', values)}";

    /// <summary>The tracked rows by key, to find what owns an owned part. A row replaced in its place is there twice, and the one that stays is kept.</summary>
    private static Dictionary<string, EntityEntry> ByKey(IEnumerable<EntityEntry> tracked)
    {
        var byKey = new Dictionary<string, EntityEntry>(StringComparer.Ordinal);
        foreach (var entry in tracked.OrderBy(e => e.State == EntityState.Deleted ? 1 : 0))
            if (entry.Metadata.FindPrimaryKey() is { } key)
                byKey.TryAdd(KeyOf(entry.Metadata, key.Properties.Select(p => Held(entry, p))), entry);
        return byKey;
    }
}
