using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The records whose people a text of an inspection order's records can speak of (roadmap 1.20 PR 7c-2), and what is needed of each to judge who may be named: when
/// it was, of what offenses, and its numbers. The records on the order, every report they are on or were made on and the reports, arrests and citations that share one of
/// their narratives, then those reports' other arrests, citations and field contacts. Read to decide: never shown.
/// </summary>
internal sealed class CourtOrderPrivateCopyRecords
{
    /// <summary>An arrest or a citation: whose it is now, when it was and what it was for.</summary>
    /// <param name="Codes">The NIBRS codes of each charge, an empty one for a charge with none.</param>
    /// <param name="Reports">Every report it is or was on, or was made on.</param>
    /// <param name="ShownOn">The reports it is on now, for a custodian who can open it; none for one who cannot.</param>
    /// <param name="FamilyViolence">What is said of each charge: that it is family violence, that it is not, or nothing.</param>
    /// <param name="Age">The age that was entered for the crime report, whatever the name record says.</param>
    internal sealed record PersonRecord(
        Guid? NameId, DateTime On, bool IsDeleted, IReadOnlyList<Guid> Reports, IReadOnlyList<Guid> ShownOn, IReadOnlyList<string> Codes, IReadOnlyList<bool?> FamilyViolence,
        string? Age, IReadOnlyList<string?> Numbers);

    /// <param name="HasUnnamedVictim">The crime report has a victim, a person, who is tied to nobody on the report.</param>
    /// <param name="HasNamedVictim">It has one who is tied to somebody. That the victim is society, or a business, says nothing of who else was one.</param>
    internal sealed record ReportRecord(
        DateTime? On, bool IsDeleted, IReadOnlyList<string> Codes, bool? FamilyViolence, IReadOnlyList<(Guid? NameId, string? Age)> Victims, bool HasUnnamedVictim, bool HasNamedVictim,
        IReadOnlyList<(Guid? NameId, string? Age)> Offenders, IReadOnlyList<string?> Numbers, string? CallNumber);

    /// <summary>Whom a protection order or a warrant that goes with one of the records names, and what it says of them.</summary>
    /// <param name="As">The name as the paper has it, where it has one.</param>
    /// <param name="Places">Where they live, work or are in school.</param>
    /// <param name="IsJuvenile">The paper is a juvenile's: the subject of the warrant, or the person whom the order restrains, was one when it was issued.</param>
    /// <param name="IsProtected">A court protects them from somebody: a victim of family violence, of a sexual offense, of stalking or of trafficking.</param>
    /// <param name="RecordId">The report, arrest or citation it goes with.</param>
    internal sealed record PaperPerson(
        Guid NameId, (string? NameType, string? Last, string? First, string? Middle)? As, DateTime? Born, IReadOnlyList<string?> Phones, IReadOnlyList<string> Places,
        bool IsJuvenile, bool IsProtected, Guid RecordId);

    /// <summary>A relative of a child, or whoever took them home, whose name was only typed on the custody record of an arrest.</summary>
    /// <param name="Family">
    /// The same person by each word after the first as a last name: who typed "Ines Ravensmoor Lopez" or "Maria Reyes (mother)" did not say which word is the
    /// family's, and whoever shares it leads to the child.
    /// </param>
    internal sealed record Relative(IReadOnlySet<string> Words, ReleaseProtections.PersonFacts Facts, ReleaseProtections.PersonFacts Family)
    {
        /// <summary>What is typed beside a name and is no part of it. "Mother" looked for as a name would take the word out of every text.</summary>
        private static readonly HashSet<string> NotNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "JR", "SR", "II", "III", "IV", "MR", "MRS", "MS", "MISS", "DR",
            "MOTHER", "MOM", "FATHER", "DAD", "PARENT", "PARENTS", "STEPMOTHER", "STEPFATHER", "GRANDMOTHER", "GRANDMA", "GRANDFATHER", "GRANDPA", "GRANDPARENT",
            "GUARDIAN", "AUNT", "UNCLE", "SISTER", "BROTHER", "RELATIVE", "LEGAL",
        };

        /// <summary>Of those, the ones that are surnames too.</summary>
        private static readonly HashSet<string> SurnamesToo = new(StringComparer.OrdinalIgnoreCase) { "PARENT", "BROTHER", "SISTER", "LEGAL" };

        public static Relative? Of(string? typed)
        {
            if (string.IsNullOrWhiteSpace(typed))
                return null;
            // Brackets only part words: what stands in them can be the name, "Grandma (Maria Reyes)".
            static string[] Split(string part) => part.Split([' ', '\t', ',', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
                .Where(word => !NotNames.Contains(word.TrimEnd('.'))).ToArray();
            var comma = typed.IndexOf(',');
            // "Reyes, Maria" and "Maria Reyes".
            string[] words = comma < 0 ? Split(typed) : [.. Split(typed[(comma + 1)..]), .. Split(typed[..comma])];
            // "Marie Parent" and "Parent, Marie": where the one other word would be a first name alone, the word that can be a surname is one, if it was
            // typed with a capital and not in brackets. "Ines (Sister)" and "Ines sister" say what Ines is.
            var family = (comma < 0 ? typed : typed[..comma]).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (words.Length == 1 && family is not null && char.IsUpper(family[0]) && SurnamesToo.Contains(family) && !words[0].Equals(family, StringComparison.OrdinalIgnoreCase))
                words = [words[0], family];
            if (words.Length == 0)
                return null;
            var (first, middle) = (words.Length > 1 ? words[0] : null, words.Length > 2 ? string.Join(' ', words[1..^1]) : null);
            static ReleaseProtections.PersonFacts Of(IEnumerable<(string Last, string? First, string? Middle)> names) =>
                new(names.Select(n => ((string?)NameTypes.Person, (string?)n.Last, n.First, n.Middle)).ToList(), [], [], [], []);
            return new Relative(PrintPseudonyms.Words(ReleaseProtections.FoldAccents(typed)).ToHashSet(StringComparer.Ordinal),
                Of([(words[^1], first, middle)]),
                Of(words.Length == 1 ? [(words[0], null, null)] : words.Skip(1).Select(last => (last, first, (string?)null))));
        }

        /// <summary>The typed name has somebody's first and last name in it.</summary>
        public bool IsNameOf(ReleaseProtections.PersonFacts person) => person.Names.Any(n =>
            PrintPseudonyms.Words(ReleaseProtections.FoldAccents(n.First)).ToList() is { Count: > 0 } first
            && PrintPseudonyms.Words(ReleaseProtections.FoldAccents(n.Last)).ToList() is { Count: > 0 } last && first.Concat(last).All(Words.Contains));
    }

    private CourtOrderPrivateCopyRecords() { }

    /// <summary>What the paper may say that there is: the records on the order, and a listed case's own report, since a case has no number but its report's.</summary>
    public required IReadOnlySet<Guid> Listed { get; init; }

    public required IReadOnlyDictionary<Guid, ReportRecord> Reports { get; init; }
    public required IReadOnlyDictionary<Guid, PersonRecord> Arrests { get; init; }
    public required IReadOnlyDictionary<Guid, PersonRecord> Citations { get; init; }

    /// <summary>The field contacts linked to any of them: the stop that led to a report is told in its narrative.</summary>
    public required IReadOnlySet<Guid> Contacts { get; init; }

    /// <summary>Of each case on the order, its report, and whom the filings in it are against.</summary>
    public required IReadOnlyDictionary<Guid, (Guid Report, IReadOnlyList<Guid> Defendants)> Cases { get; init; }

    /// <summary>
    /// Whom one of the records names by neither its list of people nor its crime report: the drivers and owners of the vehicles and items that are on it now, whoever a vehicle
    /// was said to belong to because of it, and whoever its evidence is to go back to.
    /// </summary>
    public IReadOnlyList<(Guid RecordId, Guid NameId, bool IsOn)> NamedBeside { get; private init; } = [];

    /// <summary>Whoever took a piece of its evidence away for its owner, whose name was only typed, with the record it is of.</summary>
    public IReadOnlyList<(Guid RecordId, Relative Person)> TookEvidence { get; private init; } = [];

    /// <summary>Whom the filings of the reports are against, the ones that were not discarded.</summary>
    private IReadOnlyList<(Guid RecordId, Guid NameId)> Defendants { get; init; } = [];

    /// <summary>The arrests and citations whose link to a report was taken off, with that report.</summary>
    private IReadOnlySet<(Guid RecordId, Guid ReportId)> TakenOff { get; init; } = new HashSet<(Guid, Guid)>();

    /// <summary>What each field contact is linked to.</summary>
    private IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> ContactLinks { get; init; } = new Dictionary<Guid, IReadOnlyList<Guid>>();

    public required IReadOnlyList<Relative> Relatives { get; init; }

    /// <summary>The people of the protection orders and the warrants that go with any of them: a child whom an order protects is on the order alone.</summary>
    public required IReadOnlyList<PaperPerson> OnPapers { get; init; }

    /// <summary>The cases of the reports, whether the order lists them or not.</summary>
    public required IReadOnlyList<Guid> TheirCases { get; init; }

    /// <summary>The numbers of those cases' filings, of the protection orders and the warrants, and of the evidence with what a court or a laboratory calls it.</summary>
    private IReadOnlyList<string?> PaperNumbers { get; init; } = [];

    public IEnumerable<Guid> All => Reports.Keys.Concat(Arrests.Keys).Concat(Citations.Keys).Concat(Contacts);

    /// <summary>Reads them, from the lines of the order that can still be printed.</summary>
    public static async Task<CourtOrderPrivateCopyRecords> ReadAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<CourtOrderScopeLine> lines, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        if (access.AgencyId == Guid.Empty)
            throw new InvalidOperationException("Who is on a record cannot be read without an active agency.");
        // A link that was taken off still tells who the text can speak of.
        string[] deleted = [QueryFilterNames.SoftDelete];
        List<Guid> Of(string recordType) => lines.Where(l => l.RecordType == recordType).Select(l => l.RecordId).Distinct().ToList();
        List<Guid> arrestIds = Of(CourtOrders.ArrestRecord), citationIds = Of(CourtOrders.CitationRecord), reportIds = Of(CourtOrders.IncidentRecord),
            caseIds = Of(CourtOrders.CaseRecord);
        var ofCases = await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => caseIds.Contains(c.Id)).Select(c => new { c.Id, c.IncidentId }).ToListAsync(cancellationToken);
        var listed = lines.Select(l => l.RecordId).Concat(ofCases.Select(c => c.IncidentId)).ToHashSet();
        reportIds = reportIds.Union(ofCases.Select(c => c.IncidentId)).ToList();

        // One text can be on several records: whoever is on any of them can be named in it.
        var printed = listed.ToList();
        var shared = await db.NarrativeLinks.AsNoTracking()
            .Where(l => db.NarrativeLinks.Any(own => own.NarrativeId == l.NarrativeId && printed.Contains(own.OwnerId)))
            .Select(l => new { l.OwnerType, l.OwnerId }).Distinct().ToListAsync(cancellationToken);
        List<Guid> Sharing(string ownerType) => shared.Where(l => l.OwnerType == ownerType).Select(l => l.OwnerId).ToList();
        arrestIds = arrestIds.Union(Sharing(NarrativeOwnerTypes.Arrest)).ToList();
        citationIds = citationIds.Union(Sharing(NarrativeOwnerTypes.Citation)).ToList();
        reportIds = reportIds.Union(Sharing(NarrativeOwnerTypes.Incident)).ToList();

        // The reports they are on or were made on, then what else is on those or was made on them. An arrest keeps its primary report when the link is taken off.
        reportIds = reportIds
            .Union(await db.IncidentArrestLinks.AsNoTracking().IgnoreQueryFilters(deleted).Where(l => arrestIds.Contains(l.ArrestId)).Select(l => l.IncidentId).ToListAsync(cancellationToken))
            .Union(await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => arrestIds.Contains(a.Id) && a.PrimaryIncidentId != null)
                .Select(a => a.PrimaryIncidentId!.Value).ToListAsync(cancellationToken))
            .Union(await db.IncidentCitationLinks.AsNoTracking().IgnoreQueryFilters(deleted).Where(l => citationIds.Contains(l.CitationId)).Select(l => l.IncidentId)
                .ToListAsync(cancellationToken)).ToList();
        var filings = await db.CaseFilings.AsNoTracking().IgnoreQueryFilters(deleted)
            .Where(f => f.AgencyId == access.AgencyId && (caseIds.Contains(f.CaseId) || reportIds.Contains(f.IncidentId)))
            .Select(f => new { f.CaseId, f.IncidentId, f.ArrestId, f.DefendantNameId, f.ProsecutorCaseNumber, IsGone = f.DiscardedAtUtc != null || f.IsDeleted }).ToListAsync(cancellationToken);
        arrestIds = arrestIds.Union(filings.Select(f => f.ArrestId).OfType<Guid>())
            .Union(await db.IncidentArrestLinks.AsNoTracking().IgnoreQueryFilters(deleted).Where(l => reportIds.Contains(l.IncidentId)).Select(l => l.ArrestId).ToListAsync(cancellationToken))
            .Union(await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => a.PrimaryIncidentId != null && reportIds.Contains(a.PrimaryIncidentId.Value))
                .Select(a => a.Id).ToListAsync(cancellationToken)).ToList();
        citationIds = citationIds.Union(await db.IncidentCitationLinks.AsNoTracking().IgnoreQueryFilters(deleted).Where(l => reportIds.Contains(l.IncidentId))
            .Select(l => l.CitationId).ToListAsync(cancellationToken)).ToList();
        List<Guid> all = [.. reportIds, .. arrestIds, .. citationIds];
        var contacts = await db.FieldContacts.AsNoTracking().ReadToDecide(access).Where(c => c.Links.Any(l => all.Contains(l.RecordId)))
            .Select(c => new { c.Id, c.ContactedAtUtc, LinkedTo = c.Links.Select(l => l.RecordId).ToList() }).ToListAsync(cancellationToken);
        List<Guid> everything = [.. all, .. contacts.Select(c => c.Id)];

        // ---- What each was for ----
        var onReports = (await db.IncidentArrestLinks.AsNoTracking().IgnoreQueryFilters(deleted).Where(l => arrestIds.Contains(l.ArrestId))
                .Select(l => new { RecordId = l.ArrestId, l.IncidentId, l.IsDeleted }).ToListAsync(cancellationToken))
            .Concat(await db.IncidentCitationLinks.AsNoTracking().IgnoreQueryFilters(deleted).Where(l => citationIds.Contains(l.CitationId))
                .Select(l => new { RecordId = l.CitationId, l.IncidentId, l.IsDeleted }).ToListAsync(cancellationToken)).ToLookup(l => l.RecordId);
        // Whom a custodian is offered as the person of a report comes from what they can open.
        var opens = (await db.Arrests.AsNoTracking().WhereVisibleTo(access).Where(a => arrestIds.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken))
            .Concat(await db.Citations.AsNoTracking().WhereVisibleTo(access).Where(c => citationIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(cancellationToken)).ToHashSet();
        List<Guid> ShownOn(Guid recordId) => opens.Contains(recordId) ? onReports[recordId].Where(l => !l.IsDeleted).Select(l => l.IncidentId).Distinct().ToList() : [];
        var charges = (await db.ArrestChargeLinks.AsNoTracking().Where(l => arrestIds.Contains(l.ArrestId)).Select(l => new { RecordId = l.ArrestId, l.ChargeId, l.FamilyViolence })
                .ToListAsync(cancellationToken))
            .Concat(await db.CitationChargeLinks.AsNoTracking().Where(l => citationIds.Contains(l.CitationId))
                .Select(l => new { RecordId = l.CitationId, l.ChargeId, FamilyViolence = (bool?)null }).ToListAsync(cancellationToken))
            .Concat(await db.IncidentChargeLinks.AsNoTracking().Where(l => reportIds.Contains(l.IncidentId))
                .Select(l => new { RecordId = l.IncidentId, l.ChargeId, FamilyViolence = (bool?)null }).ToListAsync(cancellationToken)).ToLookup(l => l.RecordId);
        var chargeIds = charges.SelectMany(g => g).Select(l => l.ChargeId).Distinct().ToList();
        var kinds = await db.Charges.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).Where(c => chargeIds.Contains(c.Id))
            .Select(c => new { c.Id, c.UcrCode, c.NibrsCandidateCodes, c.State, c.StatuteCode, c.StatuteCitation }).ToDictionaryAsync(c => c.Id, cancellationToken);
        // Every code a charge may stand for: one that can be a sexual offense counts as one.
        IEnumerable<string> CodesOf(Guid recordId) => charges[recordId].SelectMany(l => kinds.TryGetValue(l.ChargeId, out var kind)
            && (kind.NibrsCandidateCodes ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Prepend(kind.UcrCode)
                .Where(code => !string.IsNullOrWhiteSpace(code)).ToList() is { Count: > 0 } codes ? codes : [string.Empty]);
        List<bool?> SaidOf(Guid recordId) => charges[recordId].Select(l => l.FamilyViolence
            ?? (kinds.TryGetValue(l.ChargeId, out var kind) && FamilyViolenceCall.IsFamilyViolence(new StatuteSection(kind.State, kind.StatuteCode, kind.StatuteCitation)) ? true : null)).ToList();

        var reports = await db.Incidents.AsNoTracking().ReadToDecide(access).Where(i => reportIds.Contains(i.Id)).Select(i => new
        {
            i.Id, i.OccurredOn, i.OccurredOnOffsetMinutes, i.TimeZoneId, i.IsDeleted, i.RecordNumber, i.IncidentNum, i.PreviousIncidentNum, i.LocalNum, i.CFSNum,
            i.FamilyViolenceAnswer, i.TexasFamilyViolenceOverride,
            Offenses = i.Offenses.Select(o => o.OffenseCode).ToList(),
            Victims = i.Victims.Select(v => new { v.NameId, v.VictimType, v.Age, v.Relationships }).ToList(),
            Offenders = i.Offenders.Select(o => new { o.NameId, o.Age }).ToList(),
        }).ToListAsync(cancellationToken);
        var arrests = await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.NameId, a.ArrestedAt, a.IsDeleted, a.PrimaryIncidentId, a.RecordNumber, a.ArrestNum, a.NibrsAge, a.NibrsArrestOffenseCode }).ToListAsync(cancellationToken);
        var citations = await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => citationIds.Contains(c.Id))
            .Select(c => new { c.Id, c.DefendantNameId, c.IssueDate, c.IsDeleted, c.RecordNumber, c.CitationNum, c.NibrsAge, c.NibrsArrestOffenseCode }).ToListAsync(cancellationToken);
        if (listed.Except(caseIds).Any(id => !reports.Any(r => r.Id == id) && !arrests.Any(a => a.Id == id) && !citations.Any(c => c.Id == id)) || ofCases.Count != caseIds.Count)
            throw new InvalidOperationException("A record on the order cannot be read, so nobody can say who is on it.");
        var offenseDates = await ArrestOffenseDates.EarliestAsync(db, arrestIds, cancellationToken);

        // The court's number for a citation, and the receipt of its bond.
        var courtNumbers = (await db.CitationTexasDetails.AsNoTracking().Where(d => citationIds.Contains(d.CitationId)).Select(d => new { d.CitationId, Number = d.DocketNumber })
                .ToListAsync(cancellationToken))
            .Concat(await db.CitationOffenseDetails.AsNoTracking().Where(d => citationIds.Contains(d.CitationId)).Select(d => new { d.CitationId, Number = d.ReceiptNumber })
                .ToListAsync(cancellationToken)).ToLookup(d => d.CitationId, d => d.Number);

        var namedBeside = new List<(Guid RecordId, Guid NameId, bool IsOn)>();
        foreach (var (type, ids) in new[] { (InvolvementOwnerTypes.Incident, reportIds), (InvolvementOwnerTypes.Arrest, arrestIds), (InvolvementOwnerTypes.Citation, citationIds) })
            namedBeside.AddRange((await CourtOrderDriversAndOwners.OnAsync(db, access, type, ids, cancellationToken)).Select(x => (x.RecordId, x.NameId, true)));
        // Whose a vehicle is, as this record told: it is on the vehicle's own page, and need not be on the record.
        namedBeside.AddRange((await db.VehiclePersonLinks.AsNoTracking().Where(l => l.SourceOwnerId != null && everything.Contains(l.SourceOwnerId.Value))
            .Select(l => new { RecordId = l.SourceOwnerId!.Value, l.NameId, IsOn = l.RemovedAtUtc == null }).ToListAsync(cancellationToken)).Select(l => (l.RecordId, l.NameId, l.IsOn)));
        var evidence = await EvidenceAsync(db, access, everything, cancellationToken);
        namedBeside.AddRange(evidence.Recipients.Select(x => (x.RecordId, x.NameId, true)));

        // ---- The papers that go with them ----
        var theirCases = await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => reportIds.Contains(c.IncidentId)).Select(c => new { c.Id, c.IncidentId })
            .ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        var theirCaseIds = theirCases.Keys.ToList();
        var warrants = await db.Warrants.AsNoTracking().ReadToDecide(access)
            // And a warrant that one of the arrests served: its numbers are of a record beside these, whatever it was issued on.
            .Where(w => (w.IncidentId != null && reportIds.Contains(w.IncidentId.Value)) || (w.CitationId != null && citationIds.Contains(w.CitationId.Value))
                || (w.CaseId != null && theirCaseIds.Contains(w.CaseId.Value)) || w.Services.Any(x => x.ArrestId != null && arrestIds.Contains(x.ArrestId.Value)))
            .Select(w => new
            {
                w.IncidentId, w.CitationId, w.CaseId, w.RecordNumber, w.WarrantNumber, w.CourtCaseNumber,
                w.SubjectNameId, w.SubjectNameAsOnWarrant, w.SubjectDateOfBirthOnWarrant, w.SubjectIsJuvenile,
                Other = w.Charges.Select(x => x.OriginalCaseNumber).ToList(), StateFile = w.StateFileEntries.Select(x => x.Number).ToList(),
                Holding = w.Locates.Select(x => x.HoldingReference).ToList(), Before = w.SubjectRelinks.Select(x => x.FromNameId).ToList(),
                ServedBy = w.Services.Where(x => x.ArrestId != null && arrestIds.Contains(x.ArrestId.Value)).Select(x => x.ArrestId!.Value).ToList(),
            }).ToListAsync(cancellationToken);
        var protections = await db.ProtectionOrders.AsNoTracking().ReadToDecide(access)
            .Where(o => (o.IncidentId != null && reportIds.Contains(o.IncidentId.Value)) || (o.ArrestId != null && arrestIds.Contains(o.ArrestId.Value)))
            .Select(o => new
            {
                o.IncidentId, o.ArrestId, o.RecordNumber, o.CourtCaseNumber, o.RestrainedStreet, o.RestrainedPersonIsJuvenile,
                Parties = o.Parties.Select(x => new { x.Id, x.NameId, x.NameAsOnOrder, x.Role }).ToList(),
                Contacts = o.ProtectedContacts.Select(x => new { x.PartyId, x.Street, x.Phone, x.WorkplaceName, x.WorkplaceStreet, x.ChildCareOrSchool }).ToList(),
            }).ToListAsync(cancellationToken);
        static (string? NameType, string? Last, string? First, string? Middle)? Typed(string? name) => Relative.Of(name) is { } person ? person.Facts.Names[0] : null;
        var onPapers = warrants.SelectMany(w =>
            {
                var goesWith = w.IncidentId is { } on && reportIds.Contains(on) ? on : w.CitationId is { } citation && citationIds.Contains(citation) ? citation
                    : w.CaseId is { } of && theirCases.TryGetValue(of, out var report) ? report : w.ServedBy[0];
                // Whom it was entered on by mistake first is somebody all the same, and the text can still have them.
                return w.Before.Select(before => new PaperPerson(before, null, null, [], [], IsJuvenile: false, IsProtected: false, goesWith))
                    .Prepend(new PaperPerson(w.SubjectNameId, Typed(w.SubjectNameAsOnWarrant), w.SubjectDateOfBirthOnWarrant?.ToDateTime(TimeOnly.MinValue), [], [],
                        w.SubjectIsJuvenile, IsProtected: false, goesWith));
            })
            .Concat(protections.SelectMany(o => o.Parties.Select(x => new PaperPerson(x.NameId, Typed(x.NameAsOnOrder), null,
                [.. o.Contacts.Where(c => c.PartyId == x.Id).Select(c => c.Phone)],
                [.. o.Contacts.Where(c => c.PartyId == x.Id).SelectMany(c => new[] { c.Street, c.WorkplaceName, c.WorkplaceStreet, c.ChildCareOrSchool })
                    .Append(x.Role == ProtectionOrderPartyRole.Restrained ? o.RestrainedStreet : null).Where(place => !string.IsNullOrWhiteSpace(place)).OfType<string>()],
                o.RestrainedPersonIsJuvenile && x.Role == ProtectionOrderPartyRole.Restrained, x.Role == ProtectionOrderPartyRole.Protected,
                o.IncidentId is { } on && reportIds.Contains(on) ? on : o.ArrestId!.Value)))).ToList();

        var typed = await db.ArrestCustodies.AsNoTracking().Where(c => arrestIds.Contains(c.ArrestId) && (c.ParentName != null || c.ReleasedToName != null))
            .Select(c => new { c.ParentName, c.ReleasedToName }).ToListAsync(cancellationToken);

        return new CourtOrderPrivateCopyRecords
        {
            Listed = listed,
            Reports = reports.ToDictionary(r => r.Id, r => new ReportRecord(
                r.OccurredOn is { } when
                    ? RecordTimes.Incident(DateTime.SpecifyKind(when, DateTimeKind.Utc), r.OccurredOnOffsetMinutes, r.TimeZoneId, zone).Local.Date : null,
                r.IsDeleted, [.. r.Offenses, .. CodesOf(r.Id)],
                SaidOf(r.Id).Contains(true) ? true : ConfidentialVictims.IsFamilyViolence(r.FamilyViolenceAnswer, r.TexasFamilyViolenceOverride,
                    r.Victims.Where(v => NibrsCodes.PersonVictimTypes.Contains(v.VictimType))
                        .Select(v => (IReadOnlyCollection<string>)NibrsCodeRules.Split(v.Relationships).Select(token => NibrsRelationship.Parse(token).Code).ToList()).ToList()),
                r.Victims.Select(v => (v.NameId, v.Age)).ToList(), r.Victims.Any(v => v.NameId is null && NibrsCodes.PersonVictimTypes.Contains(v.VictimType)),
                r.Victims.Any(v => v.NameId is not null && NibrsCodes.PersonVictimTypes.Contains(v.VictimType)),
                r.Offenders.Select(o => (o.NameId, o.Age)).ToList(),
                [Text(r.RecordNumber), r.IncidentNum, r.PreviousIncidentNum, r.LocalNum], r.CFSNum)),
            Arrests = arrests.ToDictionary(a => a.Id, a => new PersonRecord(a.NameId,
                offenseDates.TryGetValue(a.Id, out var offense) && offense < a.ArrestedAt ? offense.Date : a.ArrestedAt.Date, a.IsDeleted,
                onReports[a.Id].Select(l => l.IncidentId).Concat(a.PrimaryIncidentId is { } made ? [made] : Array.Empty<Guid>()).Distinct().ToList(), ShownOn(a.Id),
                [.. CodesOf(a.Id), .. Entered(a.NibrsArrestOffenseCode)], SaidOf(a.Id), a.NibrsAge,
                [Text(a.RecordNumber), a.ArrestNum])),
            Citations = citations.ToDictionary(c => c.Id, c => new PersonRecord(
                c.DefendantNameId, c.IssueDate.Date, c.IsDeleted, onReports[c.Id].Select(l => l.IncidentId).Distinct().ToList(), ShownOn(c.Id),
                [.. CodesOf(c.Id), .. Entered(c.NibrsArrestOffenseCode)], SaidOf(c.Id), c.NibrsAge,
                [Text(c.RecordNumber), c.CitationNum, .. courtNumbers[c.Id]])),
            Contacts = contacts.Select(c => c.Id).ToHashSet(),
            ContactDates = contacts.ToDictionary(c => c.Id, c => (DateTime?)TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(c.ContactedAtUtc, DateTimeKind.Utc), zone).Date),
            Cases = ofCases.ToDictionary(c => c.Id, c => (c.IncidentId,
                (IReadOnlyList<Guid>)filings.Where(f => f.CaseId == c.Id && !f.IsGone).Select(f => f.DefendantNameId).Distinct().ToList())),
            ContactLinks = contacts.ToDictionary(c => c.Id, c => (IReadOnlyList<Guid>)c.LinkedTo),
            NamedBeside = namedBeside.Distinct().ToList(),
            TookEvidence = evidence.Typed,
            Defendants = filings.Where(f => !f.IsGone).Select(f => (f.IncidentId, f.DefendantNameId)).Distinct().ToList(),
            TakenOff = onReports.SelectMany(on => on.GroupBy(l => l.IncidentId).Where(links => links.All(l => l.IsDeleted)).Select(links => (on.Key, links.Key))).ToHashSet(),
            Relatives = typed.SelectMany(t => new[] { t.ParentName, t.ReleasedToName }).Select(Relative.Of).OfType<Relative>().ToList(),
            OnPapers = onPapers,
            TheirCases = theirCaseIds,
            PaperNumbers =
            [
                .. filings.Select(f => f.ProsecutorCaseNumber),
                .. warrants.SelectMany(w => (IEnumerable<string?>)[Text(w.RecordNumber), w.WarrantNumber, w.CourtCaseNumber, .. w.Other, .. w.StateFile, .. w.Holding]),
                .. protections.SelectMany(o => new[] { Text(o.RecordNumber), o.CourtCaseNumber }), .. evidence.Numbers,
            ],
        };

        static IEnumerable<string> Entered(string? code) => string.IsNullOrWhiteSpace(code) ? [] : [code.Trim()];
    }

    /// <summary>
    /// The evidence of the records: its numbers and seals, what another system calls a recording, the numbers of the requests to dispose of it and what a court, a prosecutor or a laboratory calls it; whom a return gives it back to;
    /// and who took it for them. The staff of a laboratory, a court or another agency who signed for it are not looked for: they are there by their office, as officers are.
    /// </summary>
    private static async Task<(IReadOnlyList<(Guid RecordId, Guid NameId)> Recipients, IReadOnlyList<(Guid RecordId, Relative Person)> Typed, IReadOnlyList<string?> Numbers)>
        EvidenceAsync(IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> records, CancellationToken cancellationToken)
    {
        var agencyId = access.AgencyId;
        // What a camera's or another system calls a recording of one of the reports, a withdrawn one too.
        var recordings = await db.DigitalEvidenceReferences.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(r => r.AgencyId == agencyId && records.Contains(r.IncidentId)).Select(r => r.ExternalId).ToListAsync(cancellationToken);
        var items = await db.EvidenceItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(i => i.AgencyId == agencyId && records.Contains(i.OwnerId)).Select(i => new { i.Id, i.OwnerId, i.TagNumber, i.SealNumber }).ToListAsync(cancellationToken);
        if (items.Count == 0)
            return ([], [], recordings);
        var (itemIds, recordOf) = (items.Select(i => i.Id).ToList(), items.ToDictionary(i => i.Id, i => i.OwnerId));
        var requests = await db.EvidenceDispositionRequests.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && r.Items.Any(i => itemIds.Contains(i.EvidenceItemId)))
            .Select(r => new
            {
                r.RecordNumber, r.RecipientNameId,
                Of = r.Items.Where(i => itemIds.Contains(i.EvidenceItemId)).Select(i => i.EvidenceItemId).ToList(),
                Terms = r.TermsVersions.Select(t => new { t.RecipientNameId, t.OrderNumber, t.PartyReference }).ToList(),
                Signed = r.SignOffs.Select(s => s.DocumentReference).ToList(),
            }).ToListAsync(cancellationToken);
        var events = await db.EvidenceCustodyEvents.AsNoTracking()
            .Where(e => e.AgencyId == agencyId && itemIds.Contains(e.EvidenceItemId)
                && (e.ReceivedByName != null || e.ExternalReference != null || e.OldSealNumber != null || e.NewSealNumber != null))
            .Select(e => new { e.EvidenceItemId, e.ReceivedByName, e.ExternalReference, e.OldSealNumber, e.NewSealNumber }).ToListAsync(cancellationToken);
        var holds = await db.EvidenceHolds.AsNoTracking()
            .Where(h => h.AgencyId == agencyId && h.OrderNumber != null
                && ((h.EvidenceItemId != null && itemIds.Contains(h.EvidenceItemId.Value)) || (h.OwnerId != null && records.Contains(h.OwnerId.Value))))
            .Select(h => h.OrderNumber).ToListAsync(cancellationToken);
        var releases = await db.EvidenceHoldReleases.AsNoTracking()
            .Where(h => h.AgencyId == agencyId && h.Reference != null
                && ((h.EvidenceItemId != null && itemIds.Contains(h.EvidenceItemId.Value)) || (h.OwnerId != null && records.Contains(h.OwnerId.Value))))
            .Select(h => h.Reference).ToListAsync(cancellationToken);
        IEnumerable<string?> references = [.. requests.SelectMany(r => r.Terms.SelectMany(t => new[] { t.OrderNumber, t.PartyReference }).Concat(r.Signed)),
            .. events.Select(e => e.ExternalReference), .. holds, .. releases];
        return (
            requests.SelectMany(r => r.Terms.Select(t => t.RecipientNameId).Append(r.RecipientNameId).OfType<Guid>().SelectMany(name => r.Of.Select(item => (recordOf[item], name))))
                .Distinct().ToList(),
            events.Select(e => (RecordId: recordOf[e.EvidenceItemId], Person: Relative.Of(e.ReceivedByName))).Where(e => e.Person is not null)
                .Select(e => (e.RecordId, e.Person!)).ToList(),
            [.. items.SelectMany(i => new[] { i.TagNumber, i.SealNumber }), .. events.SelectMany(e => new[] { e.OldSealNumber, e.NewSealNumber }),
                .. requests.Select(r => Text(r.RecordNumber)), .. references, .. recordings]);
    }

    /// <summary>Whom the records name now by something else than an entry in their lists of people.</summary>
    public IEnumerable<Guid> NamedOnRecords => Arrests.Values.Concat(Citations.Values).Where(r => !r.IsDeleted).Select(r => r.NameId)
        .Concat(Reports.Values.Where(r => !r.IsDeleted).SelectMany(r => r.Victims.Concat(r.Offenders)).Select(x => x.NameId)).OfType<Guid>()
        .Concat(Cases.Values.SelectMany(c => c.Defendants)).Concat(NamedBeside.Where(x => x.IsOn).Select(x => x.NameId));

    /// <summary>Whom an arrest or a citation is of, as it says now.</summary>
    public Guid? NameOn(Guid recordId) => (Arrests.GetValueOrDefault(recordId) ?? Citations.GetValueOrDefault(recordId))?.NameId;

    /// <summary>The days somebody on the record can have been a juvenile on: of an arrest or a citation, its own and that of each report it is on.</summary>
    public IReadOnlyList<DateTime?> DatesOf(Guid recordId) =>
        Reports.TryGetValue(recordId, out var report) ? [report.On]
        : (Arrests.GetValueOrDefault(recordId) ?? Citations.GetValueOrDefault(recordId)) is { } own
            ? [own.On, .. own.Reports.Select(id => Reports.GetValueOrDefault(id)?.On)]
        : ContactDates.TryGetValue(recordId, out var seen) ? [seen] : [];

    private IReadOnlyDictionary<Guid, DateTime?> ContactDates { get; init; } = new Dictionary<Guid, DateTime?>();

    /// <summary>
    /// Whose a line's record can be: of an arrest or a citation, whoever was arrested or cited; of a report, whoever is on it; of a case, whoever is on its report or
    /// has a filing in it.
    /// </summary>
    /// <param name="entries">The people the records list now.</param>
    public IEnumerable<Guid> PeopleOf(CourtOrderScopeLine line, IReadOnlyCollection<(Guid OwnerId, Guid NameId)> entries) => line.RecordType switch
    {
        CourtOrders.ArrestRecord or CourtOrders.CitationRecord => NameOn(line.RecordId) is { } name ? [name] : [],
        CourtOrders.IncidentRecord => OnReport(line.RecordId, entries),
        CourtOrders.CaseRecord when Cases.TryGetValue(line.RecordId, out var own) => OnReport(own.Report, entries).Concat(own.Defendants),
        _ => [],
    };

    /// <summary>The people a report has now; whoever was arrested or cited on it is one of them, where the custodian can open that arrest or citation.</summary>
    private IEnumerable<Guid> OnReport(Guid reportId, IReadOnlyCollection<(Guid OwnerId, Guid NameId)> entries) =>
        entries.Where(x => x.OwnerId == reportId).Select(x => x.NameId)
            .Concat(Reports.TryGetValue(reportId, out var report) ? report.Offenders.Concat(report.Victims).Select(x => x.NameId).OfType<Guid>() : [])
            .Concat(Arrests.Values.Concat(Citations.Values).Where(r => !r.IsDeleted && r.ShownOn.Contains(reportId)).Select(r => r.NameId).OfType<Guid>());

    /// <summary>
    /// Whoever the crime report says was, or can have been, under <paramref name="age"/>, whoever was arrested or cited among them, or whose own warrant or protection order says they were a juvenile, whatever their
    /// name record says.
    /// </summary>
    public IEnumerable<Guid> SaidUnder(int age) => Reports.Values.SelectMany(r => r.Victims.Concat(r.Offenders))
        .Concat(Arrests.Values.Concat(Citations.Values).Select(r => (r.NameId, r.Age)))
        .Where(x => x.NameId is not null && ExportJuveniles.ReportedAgeUnder(x.Age, age)).Select(x => x.NameId!.Value)
        .Concat(OnPapers.Where(x => x.IsJuvenile).Select(x => x.NameId));

    /// <summary>The ages that were entered for the crime report, by the record they are on.</summary>
    public IEnumerable<(Guid RecordId, Guid NameId, string? Age)> AgesSaid =>
        Reports.SelectMany(r => r.Value.Victims.Concat(r.Value.Offenders).Select(x => (RecordId: r.Key, x.NameId, x.Age)))
            .Concat(Arrests.Concat(Citations).Select(r => (RecordId: r.Key, r.Value.NameId, r.Value.Age)))
            .Where(x => x.NameId is not null).Select(x => (x.RecordId, x.NameId!.Value, x.Age));

    /// <summary>
    /// What an entry on the record is beside: the record itself, of an arrest or a citation every report it is or was on, and of a field contact all of that for whatever it is
    /// linked to.
    /// </summary>
    private IEnumerable<Guid> GoesWith(Guid recordId) =>
        ContactLinks.TryGetValue(recordId, out var linkedTo) ? linkedTo.SelectMany(OwnAndReports).Append(recordId) : OwnAndReports(recordId);

    private IEnumerable<Guid> OwnAndReports(Guid recordId) =>
        (Arrests.GetValueOrDefault(recordId) ?? Citations.GetValueOrDefault(recordId)) is { } own ? own.Reports.Prepend(recordId) : [recordId];

    /// <summary>
    /// The victims whose name the law keeps from the public without their asking (<see cref="ConfidentialVictims"/>): of a report, with what its arrests were for and what its
    /// citations say by themselves (<see cref="ConfidentialVictims.SaySo"/>), whoever is a victim on it or on one of those; the same of an arrest or a citation that is on no
    /// report. And whoever a protection order protects, whatever they are on the report.
    /// </summary>
    /// <remarks>
    /// Where such a record's victim is tied to nobody, or nobody is said to be the victim at all, anybody on it or beside it but a suspect can be them. For a citation on no
    /// report only where its charge says so by itself: most have no code, and a passenger is no victim of a traffic offense. Only what stands now makes somebody a suspect:
    /// not an entry taken off, a record that was deleted or a link to a report that was removed, or a filing that was discarded.
    /// </remarks>
    /// <param name="victims">Whoever has a victim's part on one of the records, or can, and whether they are there now as somebody who certainly was one.</param>
    /// <param name="others">Whoever else is in the list of people of one and is no suspect there.</param>
    /// <param name="beside">Everybody whom one names in any way.</param>
    /// <param name="suspects">Whoever is a suspect in the list of people of one now.</param>
    public IEnumerable<Guid> ConcealedVictims(
        IReadOnlyCollection<(Guid RecordId, Guid Person, bool IsCertain)> victims, IEnumerable<(Guid RecordId, Guid Person)> others,
        IEnumerable<(Guid RecordId, Guid Person)> beside, IEnumerable<(Guid RecordId, Guid Person)> suspects, Func<Guid, Guid> personOf)
    {
        var concealing = Reports.Where(r => Arrests.Values.Where(a => a.Reports.Contains(r.Key)).ToList() is var made
                && (ConfidentialVictims.AreConcealed([.. r.Value.Codes, .. made.SelectMany(a => a.Codes)],
                        ConfidentialVictims.Together(hasReport: true, r.Value.FamilyViolence, [.. made.SelectMany(a => a.FamilyViolence)]))
                    || Citations.Values.Any(c => c.Reports.Contains(r.Key)
                        && ConfidentialVictims.SaySo(c.Codes, ConfidentialVictims.Together(hasReport: true, r.Value.FamilyViolence, c.FamilyViolence)))))
            .Select(r => r.Key).ToHashSet();
        var alone = Arrests.Concat(Citations).Where(r => r.Value.Reports.Count == 0
                && ConfidentialVictims.AreConcealed(r.Value.Codes, ConfidentialVictims.Together(hasReport: false, null, r.Value.FamilyViolence)))
            .Select(r => r.Key).ToHashSet();
        var own = Arrests.Concat(Citations).Where(r => r.Value.Reports.Any(concealing.Contains)).Select(r => r.Key).Concat(alone).ToHashSet();

        var isSaid = victims.Where(v => v.IsCertain).Select(v => v.RecordId).ToHashSet();
        var unnamed = Reports.Where(r => concealing.Contains(r.Key) && (r.Value.HasUnnamedVictim || (!r.Value.HasNamedVictim && !isSaid.Contains(r.Key)))).Select(r => r.Key)
            .Concat(alone.Where(id => !isSaid.Contains(id) && (Arrests.ContainsKey(id)
                || ConfidentialVictims.SaySo(Citations[id].Codes, ConfidentialVictims.Together(hasReport: false, null, Citations[id].FamilyViolence)))))
            .ToHashSet();
        // Whoever was arrested or cited on it, or is an offender or a defendant, is no victim of it either, unless its list of people has them as something else.
        bool IsDeleted(Guid recordId) => (Arrests.GetValueOrDefault(recordId) ?? Citations.GetValueOrDefault(recordId))?.IsDeleted
            ?? Reports.GetValueOrDefault(recordId)?.IsDeleted ?? false;
        var suspected = suspects.Concat(Arrests.Concat(Citations).Where(r => r.Value.NameId is not null).Select(r => (RecordId: r.Key, Person: personOf(r.Value.NameId!.Value))))
            .Concat(Reports.SelectMany(r => r.Value.Offenders.Where(o => o.NameId is not null).Select(o => (RecordId: r.Key, Person: personOf(o.NameId!.Value)))))
            .Concat(Defendants.Select(d => (d.RecordId, Person: personOf(d.NameId))))
            .Where(x => !IsDeleted(x.RecordId))
            .SelectMany(x => GoesWith(x.RecordId).Where(record => !TakenOff.Contains((x.RecordId, record))).Select(record => (record, x.Person))).ToHashSet();
        return victims.Where(v => concealing.Contains(v.RecordId) || own.Contains(v.RecordId)).Select(v => v.Person)
            .Concat(others.Where(x => GoesWith(x.RecordId).Any(unnamed.Contains)).Select(x => x.Person))
            .Concat(beside.Where(x => GoesWith(x.RecordId).Any(record => unnamed.Contains(record) && !suspected.Contains((record, x.Person)))).Select(x => x.Person))
            .Concat(Reports.Where(r => concealing.Contains(r.Key)).SelectMany(r => r.Value.Victims).Select(v => v.NameId).OfType<Guid>().Select(personOf))
            .Concat(OnPapers.Where(x => x.IsProtected).Select(x => personOf(x.NameId)));
    }

    /// <summary>The officers who answer for one of the records, and may be named.</summary>
    public async Task<IReadOnlyList<string>> OfficersAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        var all = All.ToList();
        return await db.OfficersOfRecord.AsNoTracking().Where(o => all.Contains(o.OwnerId)).Select(o => o.Name).Distinct().ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Every number a text withholds, whosever it is: those of the people, the numbers of a booking and of the state's criminal history on an arrest, the plates and VINs, and the
    /// numbers of every record linked to one of these that is not itself on the order, which would say that it exists. The number of a record on the order stays.
    /// </summary>
    /// <param name="orderId">The inspection order: its cause number is the reader's own paper's, and that of any other order would tell that there is one.</param>
    /// <param name="ofPeople">Licence, social security and other numbers of everybody on the records.</param>
    public async Task<IReadOnlyList<(string Value, ReleaseSpanKind Kind)>> NumbersAsync(
        IApplicationDbContext db, RecordAccess access, Guid orderId, IEnumerable<string> ofPeople, CancellationToken cancellationToken)
    {
        var (arrests, citations, reports) = (Arrests.Keys.ToList(), Citations.Keys.ToList(), Reports.Keys.ToList());
        var all = All.ToList();
        var numbers = new List<string?>(ofPeople);
        foreach (var t in await db.ArrestTrackings.AsNoTracking().Where(t => arrests.Contains(t.ArrestId))
                     .Select(t => new { t.BookingNumber, t.StateTrackingNumber, t.StateIdNumber, Suffixes = t.Suffixes.Select(s => s.Suffix).ToList() }).ToListAsync(cancellationToken))
        {
            numbers.AddRange([t.BookingNumber, t.StateTrackingNumber, .. t.Suffixes.Select(s => t.StateTrackingNumber + s)]);
            if (t.StateIdNumber is { } stateId)
                numbers.AddRange(AuditIdentifierTokens.Spellings(AuditIdentifier.StateIdNumber, stateId));
        }

        // The number a jail's system has the person under, which the arrest's page shows beside these.
        numbers.AddRange(await db.InterfaceOutsideReferences.AsNoTracking()
            .Where(r => r.AgencyId == access.AgencyId && r.Kind == InterfaceReferenceKind.BookingNumber && r.RecordType == RestrictableRecordTypes.Arrest
                && arrests.Contains(r.RecordId))
            .Select(r => r.Value).ToListAsync(cancellationToken));

        // ---- The records beside them ----
        numbers.AddRange(Arrests.Concat(Citations).Where(r => !Listed.Contains(r.Key)).SelectMany(r => r.Value.Numbers));
        numbers.AddRange(Reports.Where(r => !Listed.Contains(r.Key)).SelectMany(r => r.Value.Numbers));
        // A call's number stands on the report itself, and is the call's.
        numbers.AddRange(Reports.Values.Select(r => r.CallNumber));
        numbers.AddRange((await db.CallIncidentLinks.AsNoTracking().Where(l => reports.Contains(l.IncidentId))
            .Join(db.CallsForService.AsNoTracking(), l => l.CallId, c => c.Id, (_, c) => new { c.CallNumber, c.DispatchReportNumber, c.SourceCallId }).ToListAsync(cancellationToken))
            .SelectMany(c => new[] { c.CallNumber, c.DispatchReportNumber, c.SourceCallId }));
        var contacts = Contacts.ToList();
        numbers.AddRange((await db.FieldContacts.AsNoTracking().ReadToDecide(access).Where(c => contacts.Contains(c.Id)).Select(c => c.RecordNumber).ToListAsync(cancellationToken))
            .Select(Text));
        numbers.AddRange(PaperNumbers);
        var ofOrders = all.Concat(TheirCases).ToList();
        var orders = await db.CourtOrders.AsNoTracking().ReadToDecide(access).Where(o => o.ScopeLines.Any(l => ofOrders.Contains(l.RecordId)))
            .Select(o => new { o.Id, o.Year, o.Number, o.CauseNumber, Matters = o.Matters.Select(m => new { m.CaseNumber, m.StateTrackingNumber }).ToList() })
            .ToListAsync(cancellationToken);
        // The court's number of the order that shows the records stays, also where an earlier order was made under it.
        var own = orders.Where(o => o.Id == orderId).SelectMany(o => o.Matters.Select(m => m.CaseNumber).Append(o.CauseNumber)).OfType<string>().Select(Key).ToHashSet(StringComparer.Ordinal);
        foreach (var o in orders)
            numbers.AddRange([CourtOrders.FormatNumber(o.Year, o.Number), .. o.Matters.Select(m => m.StateTrackingNumber),
                .. o.Matters.Select(m => m.CaseNumber).Append(o.CauseNumber)]);

        // Reports, arrests and citations are each numbered from the same start: a number that a record beside these has as well does not stay for one of theirs.
        IEnumerable<string> NumbersWhere(Func<Guid, bool> isOne) => Reports.Where(r => isOne(r.Key)).SelectMany(r => r.Value.Numbers)
            .Concat(Arrests.Concat(Citations).Where(r => isOne(r.Key)).SelectMany(r => r.Value.Numbers)).OfType<string>().Select(Key);
        var stays = NumbersWhere(Listed.Contains).Except(NumbersWhere(id => !Listed.Contains(id))).ToHashSet(StringComparer.Ordinal);
        List<Guid> others = [.. reports, .. arrests];
        var vehicles = await ReleaseDecideReads.VehicleNumbersAsync(db, access, others.FirstOrDefault(), others.Skip(1).ToList(), citations, cancellationToken);
        // What was typed where a number goes can be words, "CASH", "PENDING" or "per the letter of the DA": without a figure it is no number, and stays in the texts.
        return numbers.OfType<string>().Where(n => n.Any(char.IsAsciiDigit)).DistinctBy(Key).Where(n => !stays.Contains(Key(n)) && !own.Contains(Key(n)))
            .Select(n => (n, ReleaseSpanKind.LicenceOrId)).Concat(vehicles.Select(n => (n, ReleaseSpanKind.VehicleNumber))).ToList();
    }

    private static string Key(string number) => new([.. number.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant)]);

    private static string Text(long number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
