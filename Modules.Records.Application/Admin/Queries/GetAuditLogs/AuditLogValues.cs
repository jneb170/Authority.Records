using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit.Values;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// Which of the old and new values an entry holds its reader is shown (the 1.4 specification, "Old and new values"). Asked of an entry whose own text the
/// reader is shown: one whose values name a sealed or a restricted record that is closed to them is withheld whole, as one whose event names it is, so that
/// nothing ties the closed record to the one the entry is about.
/// </summary>
/// <remarks>
/// A value is content of the record, so it takes what the record takes: the reader must be able to open every record the changed row belongs to, and the
/// report it was learned from; and hold the permission its kind needs besides. A field that the record keeps from some who may open it is shown to who holds
/// what shows it there (<see cref="AuditFieldRules.NeededFor"/>). While a victim's name is protected from the reader in their agency
/// (<see cref="AuditLogPseudonyms.WithholdsNameRows"/>), no value of any record is shown: a text can name the victim, and values missing from one entry alone
/// would say which it is about. A permission is taken as held only where it reaches the whole agency. What the record's own pages show to some only, a row
/// taken off or put aside among it, goes by their rule (<see cref="KeptRowsAsync"/>). A change to a setting is
/// shown to whoever reads the log, but for a saved report or a code group that its pages keep to its owner. A kind nobody listed is shown to nobody.
/// </remarks>
internal static class AuditLogValues
{
    /// <summary>What an entry's payload says in place of values that were left out, whatever the reason.</summary>
    public const string WithheldProperty = "ChangesWithheld";

    /// <summary>The text of <see cref="WithheldProperty"/>.</summary>
    public const string WithheldMessage =
        "Old and new values are left out here. They are shown to those who may see them on the record itself.";

    private const string Values = AuditLogReadModel.ValuesProperty;

    /// <summary>How a payload that holds values is told from one that does not, in a query too.</summary>
    internal const string Marker = "\"" + AuditLogReadModel.ValuesProperty + "\":[";

    /// <summary>The payload as the event wrote it, for a rule that must not tie the entry to what its values alone name.</summary>
    public static string WithoutValues(string payload) => Read(payload) is ({ } properties, _) ? properties.ToJsonString() : payload;

    /// <summary>The payload of each of <paramref name="rows"/> that holds values, as the reader is shown it.</summary>
    public static async Task<Dictionary<Guid, string>> ShownAsync(
        IApplicationDbContext db, IEnumerable<AuditLogReadModel> rows, RecordAccess? access, ICurrentUserContext? user, bool aNameIsProtected,
        CancellationToken cancellationToken)
    {
        var held = new List<(AuditLogReadModel Row, JsonObject Event, List<Listed> Values)>();
        foreach (var row in rows)
            if (Read(row.Payload) is ({ } properties, { } values))
                held.Add((row, properties, [.. values.OfType<JsonObject>().Select(Listed.Of)]));
        if (held.Count == 0)
            return [];

        var holds = Holding(access, user);
        var aboutRecords = access is not null && !aNameIsProtected && holds(Permissions.RecordsRead) ? held.SelectMany(h => h.Values).Where(v => v.IsOfARecord).ToList() : [];
        var openable = aboutRecords.Count == 0 ? [] : await OpenableAsync(db, aboutRecords.SelectMany(v => v.Records), access!, holds, cancellationToken);
        var kept = await KeptRowsAsync(db, held.SelectMany(h => h.Values), access, aNameIsProtected, holds, cancellationToken);

        var shown = new Dictionary<Guid, string>(held.Count);
        foreach (var (row, properties, values) in held)
        {
            var allowed = values.Where(v => v.Rule is { Class: not AuditValueClass.Left } rule
                                            && (rule.Permission is null || holds(rule.Permission))
                                            && !kept.Contains(v.Row)
                                            && (!v.IsOfARecord || (openable.Count > 0 && v.Records.All(openable.Contains)))).ToList();
            var read = allowed.ConvertAll(v => v.Shown(holds));
            if (read.Count > 0)
                properties[AuditLogReadModel.ValuesProperty] = new JsonArray([.. read.Select(v => (JsonNode?)v.Json)]);
            if (allowed.Count < values.Count || read.Exists(v => !v.Whole))
                properties[WithheldProperty] = WithheldMessage;
            shown[row.Id] = properties.ToJsonString();
        }
        return shown;
    }

    /// <summary>
    /// Whether the reader holds a permission for the whole agency, as what they read may be any record's: the juvenile category by the reader's reach (a
    /// unit's holder is decided record by record on the record's page), any other permission by its scope.
    /// </summary>
    internal static Func<string, bool> Holding(RecordAccess? access, ICurrentUserContext? user) =>
        permission => user?.HasPermission(permission) == true
                      && (permission == Permissions.RestrictedJuvenile
                          ? access?.QualifiesForJuvenile == true
                          : access?.ScopeFor(permission) is null or PermissionScope.Agency);

    /// <summary>
    /// Of the rows in <paramref name="ids"/>, those their record's pages show to whoever may open the record: a file or a narrative that was not taken off it
    /// (1.8, D8; D30), and a hazard note that stands (1.12). Who is shown the others is <see cref="MaySeeTakenOff"/>.
    /// </summary>
    internal static IQueryable<Guid> StillOnItsRecord(IApplicationDbContext db, string entity, HashSet<Guid> ids) => entity switch
    {
        nameof(Attachment) => db.Attachments.Where(a => ids.Contains(a.Id) && a.RemovedAtUtc == null).Select(a => a.Id),
        nameof(Narrative) => db.Narratives.Where(n => ids.Contains(n.Id) && !n.IsDeleted).Select(n => n.Id),
        // By the UTC day, which is the agency's or a day ahead of it: a note may be taken as past a little early, never late.
        nameof(PremiseNote) => StandingPremiseNotes.Among(db, ids, DateOnly.FromDateTime(DateTime.UtcNow)),
        _ => throw new ArgumentOutOfRangeException(nameof(entity), entity, "Nobody said when such a row is off its record."),
    };

    /// <summary>Whether the reader is shown a row that is no longer on its record (<see cref="StillOnItsRecord"/>), where they may open the record.</summary>
    internal static bool MaySeeTakenOff(string entity, RecordAccess? access, Func<string, bool> holds) => entity switch
    {
        nameof(Attachment) => access?.CanSeeDeletedAttachments == true,
        nameof(Narrative) => access?.CanSeeDeletedNarratives == true,
        nameof(PremiseNote) => holds(Permissions.LocationWrite),
        _ => false,
    };

    /// <summary>
    /// Those of the rows in <paramref name="values"/> that the record's own pages do not show this reader, as <c>Entity:id</c>: a removed file (1.8, D8), a
    /// hazard note removed or past its review day (1.12), and another user's saved report or code group that is not shared with the whole agency (one shared
    /// with units is left to its own page). A saved report's name and description are typed, so none is shown while a name is protected from the reader. A row that is no
    /// longer there is kept from everybody.
    /// </summary>
    private static async Task<HashSet<string>> KeptRowsAsync(
        IApplicationDbContext db, IEnumerable<Listed> values, RecordAccess? access, bool aNameIsProtected,
        Func<string, bool> holds, CancellationToken cancellationToken)
    {
        var rows = values.Select(v => v.Row.Split(':')).Where(p => p.Length == 2 && Guid.TryParse(p[1], out _))
            .GroupBy(p => p[0], p => Guid.Parse(p[1])).ToDictionary(g => g.Key, g => g.ToHashSet());
        var kept = new HashSet<string>(StringComparer.Ordinal);

        // A deleted narrative is asked about with its record (OpenableAsync).
        foreach (var entity in new[] { nameof(Attachment), nameof(PremiseNote) })
            if (!MaySeeTakenOff(entity, access, holds))
                await KeepAllButAsync(entity, ids => StillOnItsRecord(db, entity, ids));
        var admin = holds(Permissions.AdminConfig);
        var reader = access?.UserId;
        const string agency = ReportSharings.Agency;
        await KeepAllButAsync(nameof(SavedReport), ids => db.SavedReports.Where(r => !aNameIsProtected && ids.Contains(r.Id)
            && (admin || r.OwnerUserId == reader || r.Sharing == agency)).Select(r => r.Id));
        await KeepAllButAsync(nameof(ReportCodeGroup), ids => db.ReportCodeGroups.Where(r => !aNameIsProtected && ids.Contains(r.Id)
            && (admin || r.OwnerUserId == reader || r.Sharing == agency)).Select(r => r.Id));
        return kept;

        async Task KeepAllButAsync(string entity, Func<HashSet<Guid>, IQueryable<Guid>> shown)
        {
            if (!rows.TryGetValue(entity, out var ids))
                return;
            var open = await shown(ids).ToListAsync(cancellationToken);
            kept.UnionWith(ids.Except(open).Select(id => $"{entity}:{id}"));
        }
    }

    private static (JsonObject? Event, JsonArray? Values) Read(string payload)
    {
        if (!payload.Contains(Marker, StringComparison.Ordinal))
            return default;
        try
        {
            if (JsonNode.Parse(payload) is not JsonObject properties || properties[AuditLogReadModel.ValuesProperty] is not JsonArray values)
                return default;
            properties.Remove(Values);
            return (properties, values);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <param name="Rule">Its kind's rule; null for a kind that is on no list, which is shown to nobody.</param>
    /// <param name="Records">What it belongs to and the report it was learned from, as <c>Type:id</c>.</param>
    /// <param name="Row">The row itself, as <c>Entity:id</c>.</param>
    private sealed record Listed(JsonObject Json, AuditValueRule? Rule, IReadOnlyList<string> Records, string Row)
    {
        public bool IsOfARecord => Rule is not { Class: AuditValueClass.Setting };

        public static Listed Of(JsonObject json)
        {
            var kind = Text(json["In"]) ?? Text(json["Entity"]) ?? string.Empty;
            return new(json, AuditValueCatalog.ByName.GetValueOrDefault(kind), [.. Texts(json["Of"]).Concat(Texts(json["From"]))],
                $"{Text(json["Entity"])}:{Text(json["Id"])}");
        }

        /// <summary>
        /// What the reader is shown of it: not where it was learned, which the record's own page tells to those who may open that report, nor by an id alone
        /// whom it is about; and of a field the record itself keeps from some of its readers (<see cref="AuditFieldRules.NeededFor"/>) only that it changed.
        /// </summary>
        public (JsonObject Json, bool Whole) Shown(Func<string, bool> holds)
        {
            var whole = true;
            var shown = (JsonObject)Json.DeepClone();
            shown.Remove("From");
            shown.Remove("About");
            var entity = Text(Json["Entity"]) ?? string.Empty;
            foreach (var field in (shown["Fields"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (AuditFieldRules.NeededFor(entity, Text(field["Field"]) ?? string.Empty).All(holds))
                    continue;
                foreach (var name in field.Select(p => p.Key).Where(k => k != "Field").ToList())
                    field.Remove(name);
                field["Withheld"] = true;
                whole = false;
            }
            return (shown, whole);
        }

        private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        private static IEnumerable<string> Texts(JsonNode? node) => node is JsonArray list ? list.Select(Text).OfType<string>() : [];
    }

    /// <summary>
    /// Those of <paramref name="records"/> the reader can open, by each type's own rule (<see cref="AgencyScopeExtensions"/>), a deleted one where they may see
    /// that type's deleted records. A type with no rule here cannot be opened.
    /// </summary>
    internal static async Task<HashSet<string>> OpenableAsync(
        IApplicationDbContext db, IEnumerable<string> records, RecordAccess access, Func<string, bool> holds, CancellationToken cancellationToken)
    {
        var asked = records.Distinct(StringComparer.Ordinal).Select(r => r.Split(':')).Where(p => p.Length == 2 && Guid.TryParse(p[1], out _))
            .GroupBy(p => p[0], p => Guid.Parse(p[1])).ToDictionary(g => g.Key, g => g.ToHashSet());
        var open = new HashSet<string>(StringComparer.Ordinal);

        // Narratives, photos and lines of property are opened through what they hang on.
        var through = new List<(string Record, string Owner)>();
        if (asked.Remove(nameof(Narrative), out var narratives))
        {
            // A deleted narrative's words are its record's readers' no longer (D30): for who may see deleted narratives only, as on the record.
            var theirs = await Deleted(db.Narratives).WhereVisibleTo(access).Where(n => narratives.Contains(n.Id)).Select(n => n.Id).ToListAsync(cancellationToken);
            through.AddRange((await db.NarrativeLinks.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(l => theirs.Contains(l.NarrativeId))
                .Select(l => new { l.NarrativeId, l.OwnerType, l.OwnerId }).ToListAsync(cancellationToken))
                .Select(l => ($"{nameof(Narrative)}:{l.NarrativeId}", $"{l.OwnerType}:{l.OwnerId}")));
        }
        if (asked.Remove(nameof(Mugshot), out var photos))
            through.AddRange((await db.MugshotLinks.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(l => photos.Contains(l.MugshotId))
                .Select(l => new { l.MugshotId, l.OwnerType, l.OwnerId }).ToListAsync(cancellationToken))
                .Select(l => ($"{nameof(Mugshot)}:{l.MugshotId}", $"{l.OwnerType}:{l.OwnerId}")));
        if (asked.Remove(nameof(PropertyInvolvement), out var lines))
            through.AddRange((await db.PropertyInvolvements.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(l => lines.Contains(l.Id))
                .Select(l => new { l.Id, l.OwnerType, l.OwnerId }).ToListAsync(cancellationToken))
                .Select(l => ($"{nameof(PropertyInvolvement)}:{l.Id}", $"{l.OwnerType}:{l.OwnerId}")));
        foreach (var owner in through.Select(t => t.Owner.Split(':')))
            (asked.TryGetValue(owner[0], out var ids) ? ids : asked[owner[0]] = []).Add(Guid.Parse(owner[1]));

        foreach (var (type, ids) in asked)
        {
            var visible = type switch
            {
                nameof(Incident) => Deleted(db.Incidents).WhereVisibleTo(access).Select(x => x.Id),
                nameof(Arrest) => Deleted(db.Arrests).WhereVisibleTo(access).Select(x => x.Id),
                nameof(Citation) => Deleted(db.Citations).WhereVisibleTo(access).Select(x => x.Id),
                nameof(FieldContact) => Deleted(db.FieldContacts).WhereVisibleTo(access).Select(x => x.Id),
                nameof(Case) => db.CaseReadModels.WhereVisibleTo(access).Select(x => x.Id),
                nameof(Name) => Deleted(db.Names).WhereVisibleTo(access).Select(x => x.Id),
                nameof(Location) => Deleted(db.Locations).WhereVisibleTo(access).Select(x => x.Id),
                nameof(PropertyItem) or "Property" => db.PropertyItemReadModels.WhereVisibleTo(access).Select(x => x.Id),
                nameof(Vehicle) => db.VehicleReadModels.WhereVisibleTo(access).Select(x => x.Id),
                nameof(Warrant) => db.Warrants.WhereVisibleTo(access).Select(x => x.Id),
                nameof(ProtectionOrder) => db.ProtectionOrders.WhereVisibleTo(access).Select(x => x.Id),
                nameof(EvidenceItem) => db.EvidenceItems.WhereVisibleTo(access).Select(x => x.Id),
                nameof(ReleaseRequest) => db.ReleaseRequests.WhereVisibleTo(access).Select(x => x.Id),
                _ => null,
            };
            if (visible is not null)
                open.UnionWith((await visible.Where(id => ids.Contains(id)).ToListAsync(cancellationToken)).Select(id => $"{type}:{id}"));
            // What has no rule by record is decided by the permission its kind needs, which the entry's own agency's readers alone are asked for.
            else if (AuditValueCatalog.ByName.GetValueOrDefault(type)?.Permission is { } permission && holds(permission))
                open.UnionWith(ids.Select(id => $"{type}:{id}"));
        }

        foreach (var record in through.GroupBy(t => t.Record, t => t.Owner))
            if (record.All(open.Contains))
                open.Add(record.Key);
        return open;

        static IQueryable<T> Deleted<T>(IQueryable<T> query) where T : class => query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]);
    }
}
