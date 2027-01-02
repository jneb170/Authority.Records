using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;
using Modules.Records.Application.Charges.Queries.GetChargesByArrest;
using Modules.Records.Application.Charges.Queries.GetChargesByIncident;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Release.Copies;

/// <summary>
/// One releasable element of an incident (D10): a fixed label from the catalog, its value as the section query returned
/// it to the preparer, and how the law protects it. A protected element that can only be withheld carries no value, and
/// no element's fingerprint leaves the application layer.
/// </summary>
public sealed record ReleaseElement(
    string Key,
    string Section,
    string Label,
    string? Value,
    bool IsFreeText,
    bool IsBasic,
    bool StartsUndecidedInBasic,
    ReleaseProtection Protection,
    string? ConfirmationKey,
    string? ProtectionNote,
    IReadOnlyList<ReleaseSpan> MandatorySpans)
{
    /// <summary>A hash of the content as it would be included; empty where nothing can be included.</summary>
    internal string Fingerprint { get; init; } = string.Empty;

    /// <summary>
    /// The label the issued copy gives the element where the clerk withheld it (in place and on the withheld list): the label
    /// without what it says about content the requester does not get, such as a supplement's review standing (post-MVP
    /// item 3, PR 2). Null means the label.
    /// </summary>
    public string? WithheldLabel { get; init; }

    /// <summary>
    /// For <see cref="ReleaseProtection.Withheld"/>: the system reason's code when it is not a protected person's (an order of
    /// nondisclosure, 3.3 D26). It says that such an order exists, so it is shown only to who may see the records under one.
    /// </summary>
    internal string? WithheldUnder { get; init; }

    /// <summary>
    /// Where an address given as text is plainly a street or its city (<see cref="AddressLines.PlainStretches"/>). There a word of a
    /// protected person's name is the street's or the city's, and withholding it would tell the word (roadmap 1.12).
    /// </summary>
    internal IReadOnlyList<(int Start, int End)> PlainStretches { get; init; } = [];

    /// <summary>What the text withholds whatever else the copy gives: <see cref="MandatorySpans"/> without <see cref="InOthersNames"/>.</summary>
    internal IReadOnlyList<ReleaseSpan> AlwaysWithheld { get; init; } = [];

    /// <summary>
    /// Where the text has a protected person's name, or a word of it, in the whole name of somebody else, and the elements that give that name, of
    /// those that the caller can read: "Garcia" in "John Garcia", who was arrested. <see cref="MandatorySpans"/> withholds it; <see cref="On"/>
    /// leaves it where the copy gives the name.
    /// </summary>
    internal IReadOnlyList<(ReleaseSpan Span, IReadOnlyList<(ReleaseWholeName Name, ReleaseNameGivers Givers)> Names)> InOthersNames { get; init; } = [];

    /// <summary>
    /// The element on a copy that includes the elements <paramref name="includes"/> says. "John [A.B.]" beside the arrest of John Garcia would tell the
    /// requester that A.B. is a Garcia, so there his name stays whole. On a copy that does not name him (basic information of a suspect who was not
    /// arrested; a name the clerk withheld) it is the surname that would tell: beside "Mr. [Withheld]", "John Garcia" would say what was withheld.
    /// So it would where the clerk withholds a part of that name, or the word next to it: "[Withheld] Garcia".
    /// </summary>
    internal ReleaseElement On(Func<string, bool> includes, IReadOnlyList<ReleaseClerkSpan> clerkSpans)
    {
        if (InOthersNames.Count == 0 || Value is not { } text)
            return this;
        bool IsWhole(ReleaseWholeName name)
        {
            // Over a figure too, typed onto either or by itself: "[Withheld]2 John Garcia".
            static bool IsBetween(char c) => char.IsWhiteSpace(c) || char.IsNumber(c);
            var (start, end) = (name.Start, name.End);
            while (start > 0 && IsBetween(text[start - 1]))
                start--;
            while (end < text.Length && IsBetween(text[end]))
                end++;
            return !clerkSpans.Any(s => s.Start <= end && start <= s.Start + s.Length);
        }
        return this with
        {
            MandatorySpans = ReleaseSpanFinder.Merge(AlwaysWithheld.Concat(InOthersNames
                .Where(find => !find.Names.All(name => name.Givers.Give(includes) && IsWhole(name.Name))).Select(find => find.Span))),
        };
    }

    /// <summary>The incident's own street and city, given as text because of a number in it: screens still show it whole (roadmap 1.27).</summary>
    internal bool IsIncidentStreet { get; init; }

    /// <summary>
    /// The copy prints the element among its section's fields, not as a text below them: a value, and any address, so that where an address
    /// stands never says that it has a word of a protected person's name in it.
    /// </summary>
    public bool IsField => !IsFreeText || Key.EndsWith(".contact", StringComparison.Ordinal);

    public ReleaseElementFacts Facts => new(Key, Protection, IsFreeText, Value?.Length ?? 0, Fingerprint, ConfirmationKey, WithheldUnder);
}

/// <summary>
/// The elements that give a name as a text writes it. "John Garcia" can be John Garcia and John Garcia-Reyes: where the copy has only the second, the
/// first can be a name that the clerk withheld, so everybody it can be must be on the copy, unless the copy has the name word for word.
/// </summary>
/// <param name="WordForWord">Those whose name has these words and no other.</param>
/// <param name="OfEach">For everybody whom the text can mean by it, those that give their name, with these words in it.</param>
internal sealed record ReleaseNameGivers(IReadOnlyList<string> WordForWord, IReadOnlyList<IReadOnlyList<string>> OfEach)
{
    /// <summary>A copy that includes the elements <paramref name="includes"/> says gives the name.</summary>
    public bool Give(Func<string, bool> includes) => WordForWord.Any(includes) || (OfEach.Count > 0 && OfEach.All(person => person.Any(includes)));
}

/// <summary>A person whose age the clerk must confirm before the copy is issued (D12(c)).</summary>
/// <param name="SwitchedOffModule">
/// The module of the record the person is on (arrests or citations) when the agency switched it off: nobody can read
/// that record, so nobody can confirm the age until it is switched on again, and the copy cannot be issued (fails closed).
/// </param>
/// <param name="IsHidden">
/// The record the person is on is under an order of nondisclosure, or sealed, and the caller may not see such records (roadmap 1.20; 3.3 D25):
/// they are told that somebody they cannot read about needs it, not of a record that has it.
/// </param>
public sealed record ReleaseAgeConfirmation(string Key, string Label, ModuleInfo? SwitchedOffModule = null, bool IsHidden = false);

/// <summary>Everything a release copy of one incident is built from (D10 to D15, D22).</summary>
/// <param name="Refusal">Why no copy of this incident can be prepared or issued (one of <see cref="ReleaseRefusals"/>), or null.</param>
/// <param name="RequiredAgeConfirmations">Persons in an offender role, arrested or cited whose age is unknown.</param>
/// <param name="HasDeceasedPerson">A person in the <c>Deceased</c> role: the 552.108(c-1) warning (D16).</param>
/// <param name="NamesOrders">Whether the caller may be told that an order of nondisclosure withholds something (<see cref="ReleaseProtections.NamesOrders"/>).</param>
/// <param name="WithholdsUnseen">
/// An order of nondisclosure withholds an arrest that the caller cannot open, so none of the elements is of it. The copy says all the
/// same that something was withheld, and the agency's duty to ask for a decision stands, whoever issues it (3.3 D15).
/// </param>
public sealed record ReleaseBuild(
    Guid IncidentId,
    long RecordNumber,
    string IncidentNumber,
    IReadOnlyList<ReleaseElement> Elements,
    string? Refusal,
    IReadOnlyList<ReleaseAgeConfirmation> RequiredAgeConfirmations,
    bool HasDeceasedPerson,
    bool NamesOrders,
    bool WithholdsUnseen)
{
    /// <summary>The elements a copy of <paramref name="kind"/> holds: the basic ones for basic information (D11).</summary>
    public IReadOnlyList<ReleaseElement> For(string kind) =>
        kind == ReleaseCopies.BasicInformation ? Elements.Where(e => e.IsBasic).ToList() : Elements;

    /// <summary>The elements as <paramref name="copy"/> holds them, each text with what its decisions so far withhold of it (<see cref="ReleaseElement.On"/>).</summary>
    public IReadOnlyList<ReleaseElement> For(ReleaseCopy copy)
    {
        var elements = For(copy.Kind);
        var facts = elements.ToDictionary(e => e.Key, e => e.Facts);
        var included = copy.Decisions.Where(d => d.IsIncluded && facts.TryGetValue(d.ElementKey, out var f) && !copy.InclusionLapsed(d, f))
            .Select(d => d.ElementKey).ToHashSet(StringComparer.Ordinal);
        var clerkSpans = copy.Decisions.ToDictionary(d => d.ElementKey, d => d.ClerkSpans());
        return elements.Select(e => e.On(included.Contains, clerkSpans.GetValueOrDefault(e.Key, []))).ToList();
    }

    public IReadOnlyDictionary<string, ReleaseElementFacts> FactsFor(string kind) => For(kind).ToDictionary(e => e.Key, e => e.Facts);
}

/// <summary>Why no release copy of a report can be prepared or issued: the code, and what it says to the preparer.</summary>
public static class ReleaseRefusals
{
    /// <summary>A juvenile in an offender role, arrested or cited (1.19, D12(a)).</summary>
    public const string Juvenile = "release.juvenile";

    /// <summary>
    /// The report, or a record linked to it, carries a mark no copy may be made with (<see cref="ReleaseRestrictionRule.Refuse"/>).
    /// The preparer may not be able to open the linked record, so the words do not say which it is or why.
    /// </summary>
    public const string Restricted = "release.restricted";

    /// <summary>
    /// The report is under an order of nondisclosure, and whom to withhold is not known (3.3 D15): no carried-out order says, or it
    /// names somebody the report no longer has. A copy could name them, so none is made (fails closed). Only somebody who can open
    /// such a report is told.
    /// </summary>
    public const string Nondisclosed = "release.nondisclosed";

    public static string Message(string code) => code switch
    {
        Juvenile => "This report concerns a juvenile in an offender role, arrested or cited (a deleted arrest or citation counts), " +
                    "and cannot be released to the public.",
        Nondisclosed => "This report is under a court order that keeps somebody on it from the public, and nobody on the report now is " +
                        "that person. It cannot be released until the records unit settles who it is, or the order is lifted.",
        _ => "This report cannot be released to the public. Ask a records supervisor.",
    };
}

/// <summary>
/// Builds an incident's release elements (roadmap 1.19, D10 to D15, D22). The values come from the section queries the
/// 1.7 incident print uses, sent with the caller's permissions, so a copy never holds more than its preparer can read;
/// a section they cannot read is one element that blocks issue. The protections come from <see cref="ReleaseProtections"/>,
/// read to decide whatever the caller can read. Labels are the catalog's, never record text.
/// </summary>
public sealed class IncidentReleaseBuilder(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage,
    IAgencyModules modules)
{
    public const string OffenseReport = "Offense report";

    /// <summary>
    /// Staff members' names as a public copy may print them: names only, so a user with no name set is "Unknown", never the
    /// e-mail address the display-name lookup falls back to (which an internal print may show).
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, string>> StaffNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Where(id => id != Guid.Empty).Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetNamesInJurisdictionAsync(ids, tenant.GetJurisdictionId(), cancellationToken);
    }
    public const string Persons = "Persons";
    public const string Arrests = "Arrests";
    public const string Narratives = "Narratives";

    public async Task<ReleaseBuild> BuildAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        if (!currentUser.HasPermission(Permissions.IncidentRead))
            throw new UnauthorizedAccessException("A release copy needs permission to read incidents.");
        var incident = await sender.Send(new GetIncidentByIdQuery(incidentId) { AsRecorded = true }, cancellationToken);
        if (incident is null || incident.IsDeleted)
            throw new InvalidOperationException("Incident record not found.");
        // Only those who carry court orders out can still open such a report (roadmap 1.20, D29), and nobody gives it to the public.
        if (await db.HeldForCourtOrder().AnyAsync(r => r.RecordId == incident.Id, cancellationToken))
            throw new DomainException("release.held", "This report is held for a court order and cannot be released to the public.");

        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await p.LoadAsync(cancellationToken);
        var narratives = p.Can(Permissions.RecordsRead)
            ? await sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id) { AsRecorded = true }, cancellationToken)
            : [];
        // Whoever wrote a narrative counts whether or not this caller may read it: what is withheld of a text, and so its fingerprint, is the same for all.
        var narrativeWriters = await (from link in db.NarrativeLinkReadModels.AsNoTracking()
                                      where link.OwnerType == NarrativeOwnerTypes.Incident && link.OwnerId == incident.Id
                                      join narrative in db.NarrativeReadModels.AsNoTracking() on link.NarrativeId equals narrative.Id
                                      select narrative.CreatedBy).Distinct().ToListAsync(cancellationToken);
        var writers = await StaffNamesAsync(narratives.Select(n => n.CreatedBy).Concat(narrativeWriters).Append(incident.CreatedBy), cancellationToken);
        var protections = await ReleaseProtections.LoadAsync(db, incident.Id, p, writers.Values.ToList(), cancellationToken);
        var elements = new List<ReleaseElement>();
        var number = string.IsNullOrWhiteSpace(incident.Details.IncidentNum) ? $"#{incident.RecordNumber}" : incident.Details.IncidentNum;

        // ---- Offense report ----
        elements.Add(Plain("incident.number", OffenseReport, "Incident number", number, basic: true));
        elements.Add(Plain("incident.status", OffenseReport, "Report status",
            incident.ReviewStatus is ReviewStatuses.Approved or ReviewStatuses.NotRequired
                ? incident.Status
                : $"{incident.Status} (supervisor review: {ReviewStatuses.Label(incident.ReviewStatus).ToLowerInvariant()}; not approved)",
            basic: true));
        // Post-MVP item 2: the span when an end was entered, and when the agency was told (basic information both).
        elements.Add(Plain("incident.occurred", OffenseReport, "Occurred", p.OccurredSpan(incident), basic: true));
        elements.Add(Plain("incident.reported-on", OffenseReport, "Reported on", p.ReportedOn(incident), basic: true));
        elements.Add(await LocationAsync(incident, protections, p, cancellationToken));
        elements.Add(await OffensesAsync(incident.Id, p, cancellationToken));
        // A draft the interface engine started (roadmap 1G.0, D17) was created by nobody: the officer who answers for it wrote it.
        elements.Add(Plain("incident.officer", OffenseReport, "Reporting officer",
            incident.CreatedBy == Guid.Empty && incident.Officers.FirstOrDefault(o => o.Role == OfficerOfRecordRoles.Reporting) is { } reporting
                ? reporting.Name : writers.GetValueOrDefault(incident.CreatedBy, "Unknown"),
            basic: true));
        elements.Add(new ReleaseElement("incident.description", OffenseReport, "Description",
            string.IsNullOrWhiteSpace(incident.Details.Description) ? "None entered." : incident.Details.Description,
            IsFreeText: true, IsBasic: true, StartsUndecidedInBasic: true, ReleaseProtection.None, null, null, []));

        // ---- Persons ----
        if (p.Can(Permissions.RecordsRead))
            elements.AddRange(await PersonsAsync(incident.Id, protections, cancellationToken));
        else if (protections.PersonCount > 0)
            elements.Add(Unreadable(ReleaseCopies.PersonsSection, Persons, "Persons", basic: true));

        // ---- Arrests (D22: not in the catalog while the module is switched off) ----
        var agencyId = tenant.GetAgencyId();
        var withholdsUnseen = false;
        if (modules.IsEnabled(agencyId, ModuleCatalog.Arrests))
        {
            if (p.Can(Permissions.ArrestRead))
            {
                elements.AddRange(await ArrestsAsync(incident.Id, protections, p, cancellationToken));
                bool IsUnseen(Guid id) => !elements.Any(e => e.Key.StartsWith($"arrest.{id}.", StringComparison.Ordinal));
                withholdsUnseen = protections.ArrestsUnderOrder.Any(IsUnseen);
                // One that this caller cannot open for another reason, such as a Sensitive mark, is the clerk's to decide (D12): left off without
                // a word, the copy would say that nothing was withheld. Somebody who can open it decides it, as for any part they cannot read.
                if (protections.ArrestsOnReport.Except(protections.ArrestsUnderOrder).Any(IsUnseen))
                    elements.Add(Unreadable(ReleaseCopies.ArrestsSection, Arrests, "Arrests", basic: true));
            }
            else if (protections.ArrestIds.Count > 0)
                elements.Add(Unreadable(ReleaseCopies.ArrestsSection, Arrests, "Arrests", basic: true));
        }

        // ---- Narratives ----
        if (p.Can(Permissions.RecordsRead))
        {
            var (narrative, supplement) = (0, 0);
            foreach (var n in narratives)
            {
                // Post-MVP item 3, PR 2: a supplement still in its own review says so, as the report's status does, so a
                // copy never presents one no supervisor approved as part of the approved report. The label is not part of
                // the element's fingerprint, so a clerk's decision on it stands; one the clerk withheld is listed without it,
                // so the copy tells the requester nothing about a record it does not give them.
                var label = n.IsSupplement ? $"Supplement {++supplement}" : $"Narrative {++narrative}";
                var standing = n.IsSupplement && ReviewStatuses.AwaitsApproval(n.SupplementReviewStatus ?? "") ? " (not approved)" : "";
                elements.Add(new ReleaseElement($"narrative.{n.Id}", Narratives, label + standing,
                    $"{n.Title}\n{writers.GetValueOrDefault(n.CreatedBy, "Unknown")}, {p.Time(n.CreatedAtUtc)}\n\n{n.Content}",
                    IsFreeText: true, IsBasic: false, StartsUndecidedInBasic: false, ReleaseProtection.None, null, null, [])
                { WithheldLabel = label });
            }
        }
        else if (await db.NarrativeLinks.AsNoTracking()
                     .AnyAsync(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == incident.Id, cancellationToken))
            elements.Add(Unreadable(ReleaseCopies.NarrativesSection, Narratives, "Narratives", basic: false));

        // Free text: the spans the system withholds whatever the clerk decides (D15), then every fingerprint. The values that name somebody say
        // whose whole name a copy can leave in a text.
        var givenNames = elements.Where(e => e is { IsFreeText: false, Value: not null }
                && (e.Key == "incident.officer" || e.Key.EndsWith(".name", StringComparison.Ordinal) || e.Key.EndsWith(".person", StringComparison.Ordinal)))
            .Select(e => (e.Key, Words: PrintPseudonyms.Words(e.Value).ToHashSet(StringComparer.Ordinal))).ToList();
        var giversOf = new Dictionary<string, ReleaseNameGivers>(StringComparer.Ordinal);
        ReleaseNameGivers GiversOf(string name) => giversOf.TryGetValue(name, out var givers) ? givers : giversOf[name] = FindGivers(name);
        ReleaseNameGivers FindGivers(string name)
        {
            var words = PrintPseudonyms.Words(name).ToHashSet(StringComparer.Ordinal);
            IReadOnlyList<string> By(Func<HashSet<string>, bool> gives) => givenNames.Where(given => gives(given.Words)).Select(given => given.Key).ToList();
            bool Holds(HashSet<string> given) => words.All(w => given.Contains(w) || (w.Length == 1 && given.Any(g => g[0] == w[0])));
            return new(By(words.SetEquals), protections.WhoIsWritten(name).Select(names => By(given => Holds(given) && names.Any(given.SetEquals))).ToList());
        }
        var finished = elements.Select(e => e.IsFreeText && e.Value is { } text ? WithSpans(e, text, p.State, protections, GiversOf) : e)
            .Select(e => e with { Fingerprint = FingerprintOf(e) })
            .ToList();

        // A linked arrest's or citation's person still needs their age confirmed while that module is switched off; the
        // confirmation says why nobody can make it.
        var confirmations = protections.RequiredConfirmations.Select(c =>
                ReleaseCopies.SectionOf(c.Key) == ReleaseCopies.ArrestsSection ? Off(c, ModuleCatalog.Arrests)
                : c.Key.StartsWith("citation.", StringComparison.Ordinal) ? Off(c, ModuleCatalog.Citations)
                : c)
            .ToList();
        ReleaseAgeConfirmation Off(ReleaseAgeConfirmation c, string moduleKey) =>
            modules.IsEnabled(agencyId, moduleKey) ? c : c with { SwitchedOffModule = ModuleCatalog.Find(moduleKey) };

        return new ReleaseBuild(incident.Id, incident.RecordNumber, number, finished, protections.Refusal,
            confirmations, protections.HasDeceased, protections.NamesOrders, withholdsUnseen);
    }

    /// <summary>The text with what the system withholds of it (<see cref="ReleaseProtections.NamesIn"/>).</summary>
    private static ReleaseElement WithSpans(ReleaseElement element, string text, StateProfile state, ReleaseProtections protections,
        Func<string, ReleaseNameGivers> giversOf)
    {
        var names = protections.NamesIn(text, state, element.PlainStretches);
        var always = names.Theirs.Concat(names.Shared).Concat(ReleaseSpanFinder.Find(text, state, protections.TermsButNames, protections.Identifiers)).ToList();
        return element with
        {
            MandatorySpans = ReleaseSpanFinder.Merge(always.Concat(names.InOthersNames.Select(find => find.Span))),
            AlwaysWithheld = always,
            InOthersNames = names.InOthersNames.Select(find => (find.Span,
                (IReadOnlyList<(ReleaseWholeName, ReleaseNameGivers)>)find.Names.Select(name => (name, giversOf(name.Name))).ToList())).ToList(),
        };
    }

    private static ReleaseElement Plain(string key, string section, string label, string? value, bool basic,
        ReleaseProtection protection = ReleaseProtection.None, string? confirmationKey = null, string? note = null, string? withheldUnder = null) =>
        new(key, section, label, protection == ReleaseProtection.Withheld ? null : value, IsFreeText: false, basic,
            StartsUndecidedInBasic: false, protection, confirmationKey, note, []) { WithheldUnder = withheldUnder };

    /// <summary>An element of a person, or an arrest, everything about which is withheld (<see cref="ReleaseProtections.PersonGuard.WholeUnder"/>).</summary>
    private static ReleaseElement Whole(string key, string section, string label, bool basic, ReleaseProtections.PersonGuard guard) =>
        Plain(key, section, label, null, basic, ReleaseProtection.Withheld, note: guard.Identifying.Note, withheldUnder: guard.WholeUnder);

    private static ReleaseElement Unreadable(string key, string section, string label, bool basic) =>
        new(key, section, label, null, IsFreeText: false, basic, StartsUndecidedInBasic: false, ReleaseProtection.Unreadable, null,
            "You cannot read this part of the record. Someone who can must prepare it before the copy is issued.", []);

    private async Task<ReleaseElement> LocationAsync(IncidentDto incident, ReleaseProtections protections, ReportPrinter p, CancellationToken cancellationToken)
    {
        if (incident.LocationId is not { } locationId)
            return Plain("incident.location", OffenseReport, "Location", "Not recorded", basic: true);
        if (!p.Can(Permissions.LocationRead))
            return Unreadable("incident.location", OffenseReport, "Location", basic: true);
        // A location the incident names but the query does not return is unreadable to this caller, never "none".
        if (await sender.Send(new GetLocationByIdQuery(locationId) { AsRecorded = true }, cancellationToken) is not { } location)
            return Unreadable("incident.location", OffenseReport, "Location", basic: true);

        // D14 and D22: while anyone on the report is protected, judging the location needs the people (their addresses,
        // their roles), so a preparer who cannot read them cannot decide it, and is not told why.
        if (protections.HasProtectedPerson && !p.Can(Permissions.RecordsRead))
            return Unreadable("incident.location", OffenseReport, "Location", basic: true);

        // A copy gives the street or streets and the city, never a place's name, its description or its coordinates (roadmap 1.12,
        // D24), unless they are all that says where it was: that is text somebody typed, so the clerk reads and decides it.
        var street = location.Streets ?? LocationAddressFormatter.StreetLine(location);
        var place = LocationAddressFormatter.PlaceText(location);
        // D14: withheld at a protected person's recorded address; otherwise confirmed by the clerk when anyone is protected.
        // A place's one-line address is not printed, but it tells whose address the place is.
        string[] lines = location.Kind == LocationKinds.Address ? [street] : [street, .. place is null ? [] : new[] { place }, .. AddressLines.Of(location.Address)];
        string? under = null;
        if (lines.Any(line => protections.IsProtectedAddress(locationId, line, out under)))
            return Plain("incident.location", OffenseReport, "Location", null, basic: true, ReleaseProtection.Withheld,
                note: "The incident location is a protected person's recorded address.", withheldUnder: under);
        if (street.Length == 0)
        {
            var (text, city) = (LocationAddressFormatter.ShortAddress(location), location.City?.Trim() ?? string.Empty);
            return new ReleaseElement("incident.location", OffenseReport, "Location", text,
                IsFreeText: true, IsBasic: true, StartsUndecidedInBasic: true,
                protections.HasProtectedPerson ? ReleaseProtection.NeedsLocationConfirmation : ReleaseProtection.None,
                protections.HasProtectedPerson ? protections.LocationConfirmationKey(locationId) : null,
                protections.HasProtectedPerson
                    ? "A protected person is on this report, and this place has no street: confirm the location is not their residence or a shelter."
                    : "This place has no street. Read its name or description before you include it.",
                [])
            { PlainStretches = city.Length > 0 ? [(text.Length - city.Length, text.Length)] : [] };
        }
        var address = Join(", ", street, location.City);
        var element = protections.HasProtectedPerson
            ? Plain("incident.location", OffenseReport, "Location", address, basic: true,
                ReleaseProtection.NeedsLocationConfirmation, protections.LocationConfirmationKey(locationId),
                "A protected person is on this report: confirm the location is not their residence or a shelter.")
            : Plain("incident.location", OffenseReport, "Location", address, basic: true);
        return protections.HoldsANumber(address)
            ? element with { IsFreeText = true, StartsUndecidedInBasic = true, PlainStretches = [(0, address.Length)], IsIncidentStreet = true }
            : element;
    }

    private async Task<ReleaseElement> OffensesAsync(Guid incidentId, ReportPrinter p, CancellationToken cancellationToken)
    {
        if (!p.Can(Permissions.ChargeRead))
            return Unreadable("incident.offenses", OffenseReport, "Offenses", basic: true);
        var nibrs = await sender.Send(new GetIncidentNibrsQuery(incidentId) { AsRecorded = true }, cancellationToken);
        var charges = await sender.Send(new GetChargesByIncidentQuery(incidentId), cancellationToken);
        var lines = nibrs.Offenses.Select(o => o.OffenseName)
            .Concat(charges.Select(c => string.IsNullOrWhiteSpace(c.StatuteLabel) ? c.OffenseName : $"{c.OffenseName} ({c.StatuteLabel})"))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Distinct()
            .ToList();
        return Plain("incident.offenses", OffenseReport, "Offenses", lines.Count > 0 ? string.Join("; ", lines) : "None entered.", basic: true);
    }

    private async Task<IEnumerable<ReleaseElement>> PersonsAsync(Guid incidentId, ReleaseProtections protections, CancellationToken cancellationToken)
    {
        var persons = await sender.Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId) { AsRecorded = true }, cancellationToken);
        var complainant = persons.People.FirstOrDefault(x => x.RoleValue == "ReportingParty")
                          ?? persons.People.FirstOrDefault(x => x.RoleValue == "Victim");
        var elements = new List<ReleaseElement>();
        var n = 0;
        // Whoever is withheld whole is numbered last: a gap in the numbers of a copy would say that somebody was left out.
        foreach (var (person, guard) in persons.People.Select(x => (x, protections.For(x.InvolvementId))).OrderBy(x => x.Item2.WholeUnder is not null))
        {
            var label = $"Person {++n}";
            var key = $"person.{person.InvolvementId}";
            var isComplainant = person.InvolvementId == complainant?.InvolvementId;
            var isVictim = person.RoleValue == "Victim";
            var s = person.Snapshot;

            if (guard.WholeUnder is not null)
            {
                elements.AddRange([
                    Whole($"{key}.role", Persons, label, isComplainant || isVictim, guard),
                    Whole($"{key}.name", Persons, $"{label}, name", isComplainant, guard),
                    Whole($"{key}.details", Persons, $"{label}, sex, race and age", isComplainant, guard),
                    Whole($"{key}.dob", Persons, $"{label}, date of birth", false, guard),
                    Whole($"{key}.contact", Persons, $"{label}, address and phone", false, guard),
                ]);
                continue;
            }

            elements.Add(Plain($"{key}.role", Persons, label, RoleText(person.RoleValue, isComplainant), basic: isComplainant || isVictim));

            var (protection, confirmation, note) = guard.Identifying;
            elements.Add(guard.Pseudonym is { } pseudonym
                ? Plain($"{key}.name", Persons, $"{label}, name", pseudonym, basic: isComplainant, ReleaseProtection.Pseudonym,
                    note: "A victim pseudonym is on file: the copy shows it in place of the name.")
                : new ReleaseElement($"{key}.name", Persons, $"{label}, name", protection == ReleaseProtection.Withheld ? null : s?.DisplayName ?? "Unknown",
                    IsFreeText: false, IsBasic: isComplainant, StartsUndecidedInBasic: true, protection, confirmation, note, []));
            var identifying = guard.Pseudonym is null ? (protection, confirmation, note) : (ReleaseProtection.Withheld, (string?)null, guard.Identifying.Note);
            elements.Add(Plain($"{key}.details", Persons, $"{label}, sex, race and age",
                Join(", ", s?.Sex, s?.Race, person.AgeAtTime is { } age ? $"age {age}" : AgeRange(person.EstimatedAgeLow, person.EstimatedAgeHigh)),
                basic: isComplainant, identifying.Item1, identifying.Item2, identifying.Item3));
            elements.Add(Plain($"{key}.dob", Persons, $"{label}, date of birth", ReportPrinter.Date(s?.DateOfBirth) is { Length: > 0 } dob ? dob : "Not recorded",
                basic: false, identifying.Item1, identifying.Item2, identifying.Item3));
            // An address can lead with words somebody typed about the place (roadmap 1.12: "Trailer behind Rhea's shop"), which can name
            // anyone on the report: that is text, whose names the copy withholds and the rest of which the clerk reads. So is one that reads
            // as a street and a city and has a word of a protected person's name (no rule tells for certain whose the word is), or a number the
            // copy withholds ("2003 Honda ABC1234, Austin, TX").
            elements.Add(Plain($"{key}.contact", Persons, $"{label}, address and phone",
                Join("; ", s?.Address, s?.Phone is null ? null : s.Phone + (s.PhoneExtension is null ? "" : " x" + s.PhoneExtension)) is { Length: > 0 } contact ? contact : "Not recorded",
                basic: false, identifying.Item1, identifying.Item2, identifying.Item3) with
                {
                    IsFreeText = identifying.Item1 != ReleaseProtection.Withheld
                        && (AddressLines.MayHoldTypedText(s?.Address) || protections.HoldsAName(s?.Address) || protections.HoldsANumber(s?.Address)),
                    // The address is trimmed and comes first in the value, so its stretches stand where they do in it.
                    PlainStretches = AddressLines.PlainStretches(s?.Address?.Trim()),
                });
        }
        return elements;
    }

    private async Task<IEnumerable<ReleaseElement>> ArrestsAsync(Guid incidentId, ReleaseProtections protections, ReportPrinter p, CancellationToken cancellationToken)
    {
        var arrests = await sender.Send(new GetArrestsByIncidentQuery(incidentId) { AsRecorded = true }, cancellationToken);
        var released = await db.NotHeldForCourtOrderAsync(arrests.Select(a => a.Id).ToList(), cancellationToken);
        arrests = arrests.Where(a => released.Contains(a.Id)).ToList();
        var labels = await PicklistLabelsAsync(arrests.SelectMany(a => new[] { a.AtTimeOfName?.SexId, a.AtTimeOfName?.RaceId }), cancellationToken);
        var elements = new List<ReleaseElement>();
        var n = 0;
        foreach (var (arrest, guard) in arrests.Select(a => (a, protections.ForArrest(a.Id, a.NameId))).OrderBy(x => x.Item2.WholeUnder is not null))
        {
            var label = $"Arrest {++n}";
            var key = $"arrest.{arrest.Id}";
            if (guard.WholeUnder is not null)
            {
                elements.AddRange([
                    Whole($"{key}.person", Arrests, $"{label}, person", true, guard),
                    Whole($"{key}.details", Arrests, $"{label}, age, sex and race", true, guard),
                    Whole($"{key}.when", Arrests, $"{label}, arrested", true, guard),
                    Whole($"{key}.charges", Arrests, $"{label}, charges", true, guard),
                ]);
                continue;
            }
            var name = ReportPrinter.PersonName(arrest.AtTimeOfName, arrest.SuspectName);
            var (protection, confirmation, note) = guard.Identifying;

            elements.Add(guard.Pseudonym is { } pseudonym
                ? Plain($"{key}.person", Arrests, $"{label}, person", pseudonym, basic: true, ReleaseProtection.Pseudonym,
                    note: "A victim pseudonym is on file: the copy shows it in place of the name.")
                : Plain($"{key}.person", Arrests, $"{label}, person", name, basic: true, protection, confirmation, note));
            var identifying = guard.Pseudonym is null ? (protection, confirmation, note) : (ReleaseProtection.Withheld, (string?)null, note);
            var snapshot = arrest.AtTimeOfName;
            var age = PersonAge.On(snapshot?.DateOfBirth, arrest.ArrestedAt);
            elements.Add(Plain($"{key}.details", Arrests, $"{label}, age, sex and race",
                Join(", ", age is { } years ? $"age {years}" : null, Label(labels, snapshot?.SexId), Label(labels, snapshot?.RaceId)) is { Length: > 0 } details ? details : "Not recorded",
                basic: true, identifying.Item1, identifying.Item2, identifying.Item3));
            elements.Add(Plain($"{key}.when", Arrests, $"{label}, arrested", p.WallClock(arrest.ArrestedAt, arrest.ArrestedAtZone, arrest.ArrestedAtTimeUnknown), basic: true));
            if (p.Can(Permissions.ChargeRead))
            {
                var charges = await sender.Send(new GetChargesByArrestQuery(arrest.Id), cancellationToken);
                elements.Add(Plain($"{key}.charges", Arrests, $"{label}, charges",
                    charges.Count == 0 ? "None entered." : string.Join("; ", charges.GroupBy(c => c.ChargeId).Select(ChargeText)),
                    basic: true));
            }
            else
                elements.Add(Unreadable($"{key}.charges", Arrests, $"{label}, charges", basic: true));
        }
        return elements;
    }

    private async Task<IReadOnlyDictionary<Guid, string>> PicklistLabelsAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        return wanted.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.PicklistItems.AsNoTracking().Where(x => wanted.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Label, cancellationToken);
    }

    /// <summary>A charge once, whatever number of lines it has on the arrest, with their counts when there is more than one.</summary>
    private static string ChargeText(IEnumerable<RecordChargeDto> lines)
    {
        var all = lines.ToList();
        var counts = all.Sum(c => c.ArrestLine?.Counts ?? 1);
        return (string.IsNullOrWhiteSpace(all[0].LevelLabel) ? all[0].OffenseName : $"{all[0].OffenseName} ({all[0].LevelLabel})")
            + (counts > 1 ? $", {counts} counts" : "");
    }

    private static string? Label(IReadOnlyDictionary<Guid, string> labels, Guid? id) => id is { } value ? labels.GetValueOrDefault(value) : null;

    /// <summary>The role as a release copy names it (catalog): the four public ones, anything else "Other".</summary>
    private static string RoleText(string? role, bool complainant) =>
        complainant ? "Complainant" : role switch
        {
            "Victim" => "Victim",
            "Suspect" => "Suspect",
            "Witness" => "Witness",
            "ReportingParty" => "Complainant",
            _ => "Other",
        };

    private static string? AgeRange(int? low, int? high) =>
        (low, high) switch
        {
            ({ } l, { } h) => $"age {l} to {h} (estimated)",
            ({ } l, null) => $"age {l} or over (estimated)",
            (null, { } h) => $"age under {h + 1} (estimated)",
            _ => null,
        };

    private static string Join(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));

    /// <summary>
    /// A hash of what would be included: the key, the value and, for free text, the spans the system withholds, and which of them are in somebody
    /// else's name. Whether the copy gives that name is no part of it: whoever decides on the name need not read the text again, and somebody who
    /// cannot read the arrest that gives it has the same hash.
    /// </summary>
    private static string FingerprintOf(ReleaseElement element)
    {
        if (element.Value is null || element.Protection is ReleaseProtection.Withheld or ReleaseProtection.Unreadable)
            return string.Empty;
        var spans = string.Join(";", element.MandatorySpans.Select(s => $"{s.Start}:{s.Length}:{s.ReasonCode}:{s.Replacement}"));
        if (element.InOthersNames.Count > 0)
            spans += "\u001f" + string.Join(";", element.InOthersNames.Select(name => (name.Span.Start, name.Span.Length)).Distinct().Order()
                .Select(span => $"{span.Start}:{span.Length}"));
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{element.Key}\u001f{element.Value}\u001f{spans}"));
        return Convert.ToHexString(bytes);
    }
}

/// <summary>
/// What the law protects on an incident (D12 to D15), read to decide (<c>ReadToDecide</c>): every person on the report
/// and on its linked arrests and citations, whatever the preparer can read, deleted name records included. A person is
/// protected as a person: by their name, resolved through merges, in every role they hold on the report and on its
/// linked arrests. Its values decide and are never shown; only the pseudonym, which is public by design, reaches an
/// element. Fails closed: when the incident cannot be read nothing is built, and an age that cannot be settled needs
/// the clerk's confirmation.
/// </summary>
internal sealed partial class ReleaseProtections
{
    // In order of strength. An order of nondisclosure is above a pseudonym: the copy says nothing of the person at all then, and
    // their pseudonym would.
    private enum Guard { None, AgeUnknown, Child, HeldForCourtOrder, Pseudonym, Nondisclosed }

    private const string HeldNote = "This person's record is held: identifying details are withheld.";
    private const string NondisclosedNote = "Under a court order restricting disclosure: everything about this person is withheld.";

    /// <summary>What <see cref="NondisclosedNote"/> says to somebody who may not see the records under such an order (3.3 D25).</summary>
    private const string WholeNote = "This person is protected by law: everything about them is withheld.";

    private readonly Dictionary<Guid, PersonGuard> _byInvolvement = [];
    private readonly Dictionary<Guid, PersonGuard> _byArrest = [];

    // Each protected address, with the reason's code when it is only that of somebody under an order of nondisclosure.
    private readonly Dictionary<Guid, string?> _protectedAddressIds = [];
    private readonly Dictionary<string, string?> _protectedStreetLines = new(StringComparer.Ordinal);
    private readonly SortedSet<Guid> _protectedPeople = [];

    /// <summary>How many people are on the report, whatever the preparer can read.</summary>
    public int PersonCount { get; private set; }

    /// <summary>The linked arrests that are not deleted, whatever the preparer can read, but for those whose seal is closed to them (3.3 D25).</summary>
    public List<Guid> ArrestIds { get; } = [];

    /// <summary>
    /// Those withheld whole under an order of nondisclosure, whatever the preparer can read, but for those whose seal is closed to them (3.3
    /// D25): only the ones linked to the report, since a copy has no part for one that was made on it and taken off since.
    /// </summary>
    public List<Guid> ArrestsUnderOrder { get; } = [];

    /// <summary>
    /// The arrests on the report now, whatever the caller can open, but for those that are held for a court order and those whose seal is closed
    /// to the caller (3.3 D25).
    /// </summary>
    public List<Guid> ArrestsOnReport { get; } = [];

    /// <summary>The protected persons' names, whole and by their parts.</summary>
    public List<ProtectedTerm> Names { get; } = [];

    /// <summary>What else the record knows of them: addresses, telephone numbers and dates of birth.</summary>
    public List<ProtectedTerm> TermsButNames { get; } = [];

    /// <summary>
    /// The protected persons' whole names, in either order: what still names somebody in a street or a city, where a word that is only part
    /// of a name (<see cref="NameWords"/>) is the street's or the city's.
    /// </summary>
    public List<ProtectedTerm> WholeNames { get; } = [];

    /// <summary>Each protected person's surname, first name and middle name, and the words of a compound one that say who they are by themselves.</summary>
    public List<ProtectedTerm> NameWords { get; } = [];

    // Every word of a compound name ("Garcia" of "Garcia Lopez"), one that a copy leaves too.
    private readonly List<ProtectedTerm> _wordsWithinNames = [];

    /// <summary>
    /// The words of the names of everybody on the report whom nothing protects, and of its officers and writers, whom the copy names. One that
    /// is also a word of a protected person's compound name is left to the clerk: "John [A.B.]" for John Garcia would tell the requester that
    /// A.B. is a Garcia.
    /// </summary>
    private readonly HashSet<string> _wordsOfOthers = new(StringComparer.Ordinal);

    /// <summary>
    /// The same of the people and officers of a record that the report still leads to but has no part for: one that was deleted or is held for a
    /// court order, and an arrest made on the report and taken off since. The text can still name them, so the word is withheld without the
    /// pseudonym (<see cref="ProtectedTerm.IsShared"/>).
    /// </summary>
    private readonly HashSet<string> _wordsOfFormer = new(StringComparer.Ordinal);

    // The names of all of these, each in one form (PrintPseudonyms.NameKey): a surname, first or middle name that is in one of them is somebody else's too.
    private readonly HashSet<string> _otherNames = new(StringComparer.Ordinal);

    // Each of them, but for whoever can be somebody that is withheld by name: the words of each of their whole names, and those names as a text
    // writes them.
    private readonly List<(IReadOnlyList<HashSet<string>> Names, IReadOnlyList<string> AsWritten)> _others = [];

    // The words of every name that is withheld, and the initials that stand for a first name.
    private readonly HashSet<string> _protectedWords = new(StringComparer.Ordinal);
    private readonly HashSet<char> _protectedInitials = [];
    private IReadOnlyList<string>? _namesOfOthers;

    /// <summary>
    /// The whole names, as a text writes them, of whoever else has a word of a protected person's name ("John Garcia", "John E. Garcia"). Only one with a
    /// word that no protected person has: "M. Garcia" and "Elena Garcia" can be Maria Elena Garcia.
    /// </summary>
    public IReadOnlyList<string> NamesOfOthers => _namesOfOthers ??= _others.SelectMany(other => other.AsWritten).Distinct(StringComparer.OrdinalIgnoreCase).Where(name =>
    {
        var words = Printing.PrintPseudonyms.Words(name).ToList();
        return words.Any(_protectedWords.Contains) && words.Any(w => w.Length > 1 && !_protectedWords.Contains(w) && !_protectedInitials.Contains(w[0]));
    }).ToList();

    /// <summary>
    /// Everybody whom a text can mean by one of <see cref="NamesOfOthers"/>, each by the words of their whole names: "John Garcia" is John Garcia, and
    /// John Garcia-Reyes by one of his surnames.
    /// </summary>
    public IEnumerable<IReadOnlyList<HashSet<string>>> WhoIsWritten(string name)
    {
        var key = Printing.PrintPseudonyms.NameKey(name);
        return _others.Where(other => other.AsWritten.Any(written => Printing.PrintPseudonyms.NameKey(written) == key)).Select(other => other.Names);
    }

    /// <summary>A word that the name of somebody protected has in it, however it is joined to another there.</summary>
    public bool IsProtectedWord(string word) => Printing.PrintPseudonyms.Words(word).Any(_protectedWords.Contains);

    public List<(string Value, ReleaseSpanKind Kind)> Identifiers { get; } = [];
    public List<ReleaseAgeConfirmation> RequiredConfirmations { get; } = [];
    public string? Refusal { get; private set; }
    public bool HasDeceased { get; private set; }
    public bool HasProtectedPerson => _protectedPeople.Count > 0;

    /// <summary>The text has a protected person's surname, first name or middle name in it, or a word of one that is compound.</summary>
    public bool HoldsAName(string? text) => text is { Length: > 0 } && ReleaseSpanFinder.FoldApostrophes(text) is var folded
        && NameWords.Concat(_wordsWithinNames).Distinct().SelectMany(ReleaseSpanFinder.TermPatterns).Any(pattern => pattern.IsMatch(folded));

    /// <summary>The text has a number in it that a copy withholds: a recorded one of anybody or any vehicle on the record, or a VIN.</summary>
    public bool HoldsANumber(string? text) => text is { Length: > 0 } && ReleaseSpanFinder.HoldsNumber(text, Identifiers);

    /// <summary>
    /// Whether the caller may be told that an order of nondisclosure withholds something (3.3 D25): they can open every record under one
    /// here, the report among them. To say it of one they cannot open would tell them that it exists, whatever keeps it from them.
    /// </summary>
    public bool NamesOrders { get; private set; }

    /// <summary>
    /// For the media blotter (roadmap 1.21, D39(b)): someone on the report or on its linked records is a child at the time
    /// in a role other than an offender's, or a victim with a pseudonym in force. A person whose age is unknown is not
    /// counted here: they are in <see cref="UnknownAges"/>.
    /// </summary>
    public bool HasChildOrPseudonym { get; private set; }

    private readonly List<ReleaseAgeConfirmation> _unknownAgeOthers = [];

    /// <summary>
    /// For the media blotter (roadmap 1.21, D39(c)): every person whose age is unknown, each by a key tied to the person, so a
    /// confirmation answers for that person only: the offender-role, arrested and cited people of
    /// <see cref="RequiredConfirmations"/>, and anyone in another role (businesses excepted), by their name record.
    /// </summary>
    public IReadOnlyList<ReleaseAgeConfirmation> UnknownAges => [.. RequiredConfirmations, .. _unknownAgeOthers];

    /// <param name="mayBeTold">
    /// Of the people with no known age, those the caller may be told of. The others have none only on a record that is sealed, or under an order of
    /// nondisclosure, and closed to the caller: they are told that somebody they cannot read about needs it, not who (3.3 D25).
    /// </param>
    private void NoteGuards(IReadOnlyDictionary<Guid, Guard> guardOf, IReadOnlySet<Guid> mayBeTold)
    {
        HasChildOrPseudonym = guardOf.Values.Any(g => g is Guard.Child or Guard.Pseudonym);
        foreach (var person in guardOf.Where(g => g.Value == Guard.AgeUnknown).Select(g => g.Key).Order())
            _unknownAgeOthers.Add(new ReleaseAgeConfirmation($"name.{person:N}.child", "A victim, witness or other person who is not an offender",
                IsHidden: !mayBeTold.Contains(person)));
    }

    /// <summary>
    /// The location's confirmation key (D14), tied to who is protected: a person protected later, or another location,
    /// asks the clerk again.
    /// </summary>
    public string LocationConfirmationKey(Guid locationId)
    {
        var facts = string.Join(",", _protectedPeople.Prepend(locationId));
        return "incident.location." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(facts)))[..16].ToLowerInvariant();
    }

    /// <summary>How a person's identifying elements are protected, and their pseudonym if one is in force.</summary>
    /// <param name="WholeUnder">
    /// The reason's code when everything about the person, or the arrest, is withheld and not only what identifies them: the part
    /// they had, and when and for what they were arrested (an order of nondisclosure, 3.3 D15).
    /// </param>
    public sealed record PersonGuard(
        (ReleaseProtection Protection, string? ConfirmationKey, string? Note) Identifying, string? Pseudonym, string? WholeUnder = null);

    private static readonly PersonGuard Open = new((ReleaseProtection.None, null, null), null);

    /// <summary>
    /// A person the section queries show but the protections did not read (a projection not yet caught up): nothing is
    /// known about them, so they cannot be decided (fails closed).
    /// </summary>
    private static readonly PersonGuard NotRead = new((ReleaseProtection.Unreadable, null,
        "This person's protections could not be read, so their details cannot be decided yet."), null);

    private readonly HashSet<Guid> _readInvolvements = [];
    private readonly HashSet<Guid> _readArrests = [];

    public PersonGuard For(Guid involvementId) =>
        _byInvolvement.TryGetValue(involvementId, out var guard) ? guard : _readInvolvements.Contains(involvementId) ? Open : NotRead;

    public PersonGuard ForArrest(Guid arrestId, Guid? nameId) =>
        _byArrest.TryGetValue(arrestId, out var guard) ? guard : _readArrests.Contains(arrestId) ? Open : NotRead;

    /// <summary>
    /// An age confirmation's key for a linked record, tied to the person it names: an arrest or citation later pointed
    /// at someone else asks the clerk again.
    /// </summary>
    private static string RecordKey(string type, Guid recordId, Guid? nameId) =>
        $"{type}.{recordId}.name.{(nameId is { } id ? id.ToString("N") : "none")}";

    /// <param name="under">The reason's code (<see cref="ReleaseElement.WithheldUnder"/>), or null for a protected person's.</param>
    public bool IsProtectedAddress(Guid locationId, string streetLine, out string? under)
    {
        var byId = _protectedAddressIds.TryGetValue(locationId, out var idUnder);
        var byStreet = _protectedStreetLines.TryGetValue(Printing.PrintPseudonyms.NormaliseStreet(streetLine), out var streetUnder);
        under = byId && byStreet ? (idUnder == streetUnder ? idUnder : null) : byId ? idUnder : streetUnder;
        return byId || byStreet;
    }

    /// <summary>An address of two people, one of them protected otherwise than by an order of nondisclosure, is withheld as that one's.</summary>
    private static void Protect<TKey>(Dictionary<TKey, string?> addresses, TKey address, string? under) where TKey : notnull =>
        addresses[address] = addresses.TryGetValue(address, out var before) && before != under ? null : under;

    /// <param name="writers">
    /// The names of the staff who wrote the report and its narratives. Null only for output with no text that somebody typed, where a plate, a
    /// VIN or a word of a name could be.
    /// </param>
    public static async Task<ReleaseProtections> LoadAsync(
        IApplicationDbContext db, Guid incidentId, ReportPrinter p, IReadOnlyCollection<string>? writers, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var result = new ReleaseProtections();
        var adultAge = p.AdultCriminalAge;
        var childAge = Math.Max(p.State.ChildVictimAge, adultAge);

        var incident = await db.Incidents.AsNoTracking().ReadToDecide(access)
            .Where(i => i.Id == incidentId)
            .Select(i => new { i.JurisdictionId, i.OccurredOn, i.OccurredOnOffsetMinutes, i.TimeZoneId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("The protections on this incident cannot be read, so no release copy can be made.");
        // Age at the time: the occurred date in the incident's zone. With none recorded, only a date the record itself
        // gives (the person's involvement, the arrest, the citation) counts; with none, the age is unknown.
        DateTime? occurred = incident.OccurredOn is { } when
            ? RecordTimes.Incident(DateTime.SpecifyKind(when, DateTimeKind.Utc), incident.OccurredOnOffsetMinutes, incident.TimeZoneId, p.Zone).Local.Date
            : null;

        var involvements = await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == incidentId && x.UnlinkedAtUtc == null && !x.IsDeleted)
            .Select(x => new { x.Id, x.NameId, x.RoleId, x.InvolvedOn, x.EstimatedAgeLow, x.EstimatedAgeHigh, x.Snapshot })
            .ToListAsync(cancellationToken);
        result.PersonCount = involvements.Count;
        var roleIds = involvements.Select(x => x.RoleId).Distinct().ToList();
        // The roles are reference data; a deleted one still says which role it was (an unknown role counts as an
        // offender's, so a role that cannot be read fails closed).
        var roles = await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(x => roleIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Value, cancellationToken);
        foreach (var x in involvements)
            result._readInvolvements.Add(x.Id);
        var pseudonyms = await db.VictimPseudonyms.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == incidentId && x.WithdrawnAtUtc == null)
            .Select(x => new { x.InvolvementId, x.NameId, x.Pseudonym })
            .ToListAsync(cancellationToken);

        var arrestIds = await db.IncidentArrestLinks.AsNoTracking().Where(l => l.IncidentId == incidentId).Select(l => l.ArrestId).ToListAsync(cancellationToken);
        var arrests = await db.Arrests.AsNoTracking().ReadToDecide(access)
            .Where(a => arrestIds.Contains(a.Id) || a.PrimaryIncidentId == incidentId)
            .Select(a => new { a.Id, a.NameId, a.ArrestedAt, a.IsDeleted, a.PrimaryIncidentId })
            .ToListAsync(cancellationToken);
        var arrestSnapshots = await ReleaseDecideReads.ArrestSnapshotsAsync(db, access, arrests.Select(a => a.Id).ToList(), cancellationToken);
        var arrestOffenses = await ArrestOffenseDates.EarliestAsync(db, arrests.Select(a => a.Id).ToList(), cancellationToken);
        var citationIds = await db.IncidentCitationLinks.AsNoTracking().Where(l => l.IncidentId == incidentId).Select(l => l.CitationId).ToListAsync(cancellationToken);
        var citations = await db.Citations.AsNoTracking().ReadToDecide(access)
            .Where(c => citationIds.Contains(c.Id))
            .Select(c => new { c.Id, c.DefendantNameId, c.IssueDate, c.IsDeleted })
            .ToListAsync(cancellationToken);
        var citationSnapshots = await ReleaseDecideReads.CitationSnapshotsAsync(db, access, citations.Select(c => c.Id).ToList(), cancellationToken);
        var vehicleNumbers = writers is null ? new HashSet<string>() : await ReleaseDecideReads.VehicleNumbersAsync(
            db, access, incidentId, arrests.Select(a => a.Id).ToList(), citations.Select(c => c.Id).ToList(), cancellationToken);

        // The people listed on the linked arrests and citations themselves (D12 covers everyone on the incident and on
        // its linked arrests and citations).
        var recordIds = arrests.Select(a => a.Id).Concat(citations.Select(c => c.Id)).ToList();
        // One held for a court order (roadmap 1.20, D29) is no part of the report any more: nothing is asked or decided about it,
        // which would say that it is there. Who it was about is still taken out of the text.
        var held = recordIds.Except(await db.NotHeldForCourtOrderAsync(recordIds, cancellationToken)).ToHashSet();
        // What a restriction on the report or on a linked record does to a copy (PublicOutputRestrictions, the one table). One held
        // for a court order is out of the report already.
        var marks = await ReleaseDecideReads.MarksAsync(db, recordIds.Except(held).Append(incidentId).ToList(), cancellationToken);
        var releaseRules = marks.ToDictionary(m => m.Key, m => PublicOutputRestrictions.ForRelease(m.Value));
        var nondisclosedRecords = releaseRules.Where(r => r.Value == ReleaseRestrictionRule.WithholdPerson).Select(r => r.Key).ToHashSet();
        var incidentNondisclosed = nondisclosedRecords.Contains(incidentId);
        // The other reports under such an order that a linked arrest or citation is on as well, with whom each order names.
        var elsewhere = await ReleaseDecideReads.OtherReportsUnderOrderAsync(db, access, incidentId,
            arrests.Where(a => a.PrimaryIncidentId is { } first && first != incidentId).Select(a => (a.Id, a.PrimaryIncidentId!.Value)).ToList(),
            recordIds.Except(held).ToList(), cancellationToken);
        var onOrders = incidentNondisclosed ? await ReleaseDecideReads.NondisclosedNamesAsync(db, access, incidentId, cancellationToken) : [];
        var onRecords = await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => (x.OwnerType == InvolvementOwnerTypes.Arrest || x.OwnerType == InvolvementOwnerTypes.Citation)
                        && recordIds.Contains(x.OwnerId) && x.UnlinkedAtUtc == null && !x.IsDeleted)
            .Select(x => new { x.Id, x.OwnerType, x.OwnerId, x.NameId, x.RoleId, x.InvolvedOn, x.EstimatedAgeLow, x.EstimatedAgeHigh, x.Snapshot })
            .ToListAsync(cancellationToken);
        var recordRoleIds = onRecords.Select(x => x.RoleId).Where(id => !roles.ContainsKey(id)).Distinct().ToList();
        if (recordRoleIds.Count > 0)
            foreach (var (id, value) in await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                         .Where(x => recordRoleIds.Contains(x.Id))
                         .ToDictionaryAsync(x => x.Id, x => x.Value, cancellationToken))
                roles[id] = value;

        // Every name, resolved to the one it was merged into (D13: a pseudonym, or a child, is protected after a merge).
        var nameIds = involvements.Select(x => (Guid?)x.NameId).Concat(pseudonyms.Select(x => (Guid?)x.NameId))
            .Concat(arrests.Select(a => a.NameId)).Concat(citations.Select(c => c.DefendantNameId))
            .Concat(onRecords.Select(x => (Guid?)x.NameId)).Concat(onOrders.Select(x => (Guid?)x.NameId))
            .Concat(elsewhere.SelectMany(x => x.NameIds).Select(id => (Guid?)id))
            .OfType<Guid>().Distinct().ToList();
        var (names, survivorOf) = await ReleaseDecideReads.NamesAsync(db, access, nameIds, cancellationToken);
        Guid Person(Guid nameId) => survivorOf.GetValueOrDefault(nameId, nameId);
        DateTime? OffenseOf(Guid? arrestId) => arrestId is { } id && arrestOffenses.TryGetValue(id, out var on) ? on : null;
        ReleaseDecideReads.NameFacts? NameOf(Guid? nameId) => nameId is { } id ? names.GetValueOrDefault(Person(id)) ?? names.GetValueOrDefault(id) : null;

        // Every recorded licence, ID and social security number of anyone on the record, and every plate and VIN of a vehicle on
        // it, are withheld from free text (D15).
        foreach (var name in names.Values)
        {
            result.AddIdentifier(name.DriversLicenseNumber, ReleaseSpanKind.LicenceOrId);
            result.AddIdentifier(name.SocialSecurityNumber, ReleaseSpanKind.SocialSecurity);
            foreach (var identifier in name.Identifiers)
                result.AddIdentifier(identifier, ReleaseSpanKind.LicenceOrId);
        }
        foreach (var snapshot in arrestSnapshots.Values.Concat(citationSnapshots.Values))
        {
            result.AddIdentifier(snapshot.DriversLicenseNumber, ReleaseSpanKind.LicenceOrId);
            result.AddIdentifier(snapshot.SocialSecurityNumber, ReleaseSpanKind.SocialSecurity);
        }
        // The state ID number on a linked arrest, however it is written: with the state's letters, or without its leading zeros.
        var ownArrestIds = arrests.Select(a => a.Id).ToList();
        foreach (var stateId in await db.ArrestTrackings.AsNoTracking().Where(t => ownArrestIds.Contains(t.ArrestId) && t.StateIdNumber != null)
                     .Select(t => t.StateIdNumber!).ToListAsync(cancellationToken))
            foreach (var written in AuditIdentifierTokens.Spellings(AuditIdentifier.StateIdNumber, stateId))
                result.AddIdentifier(written, ReleaseSpanKind.LicenceOrId);
        foreach (var number in vehicleNumbers)
            result.AddIdentifier(number, ReleaseSpanKind.VehicleNumber);

        // Every date of birth a record copied for a person counts wherever that person is judged (any of them could be
        // the true one; an age is settled only when all agree).
        var copiedBirths = new Dictionary<Guid, List<DateTime?>>();
        void Copied(Guid? nameId, DateTime? birth)
        {
            if (nameId is not { } id || birth is null)
                return;
            var person = Person(id);
            if (!copiedBirths.TryGetValue(person, out var list))
                copiedBirths[person] = list = [];
            list.Add(birth);
        }
        foreach (var x in involvements)
            Copied(x.NameId, x.Snapshot?.DateOfBirth);
        foreach (var x in onRecords)
            Copied(x.NameId, x.Snapshot?.DateOfBirth);
        foreach (var arrest in arrests)
            Copied(arrest.NameId, arrestSnapshots.GetValueOrDefault(arrest.Id)?.DateOfBirth);
        foreach (var citation in citations)
            Copied(citation.DefendantNameId, citationSnapshots.GetValueOrDefault(citation.Id)?.DateOfBirth);
        List<DateTime?> BirthsOf(Guid? nameId, DateTime? copied) =>
            Births(copied, NameOf(nameId)).Concat(nameId is { } id ? copiedBirths.GetValueOrDefault(Person(id)) ?? [] : []).ToList();

        // Everybody by the names the report and its records have for them, and their name records.
        var ofRecords = arrests.Select(a => (a.Id, a.NameId, Copy: arrestSnapshots.GetValueOrDefault(a.Id)))
            .Concat(citations.Select(c => (c.Id, NameId: c.DefendantNameId, Copy: citationSnapshots.GetValueOrDefault(c.Id)))).ToList();
        var onTheReport = involvements.Select(x => (NameId: (Guid?)x.NameId, CopyOf: (Guid?)null, x.Snapshot?.LastOrBusinessName, x.Snapshot?.FirstName, x.Snapshot?.MiddleName, x.Snapshot?.DateOfBirth))
            .Concat(onRecords.Select(x => (NameId: (Guid?)x.NameId, CopyOf: (Guid?)null, x.Snapshot?.LastOrBusinessName, x.Snapshot?.FirstName, x.Snapshot?.MiddleName, x.Snapshot?.DateOfBirth)))
            .Concat(ofRecords.Select(r => (r.NameId, CopyOf: (Guid?)r.Id, r.Copy?.LastOrBusinessName, r.Copy?.FirstName, r.Copy?.MiddleName, r.Copy?.DateOfBirth)))
            .Where(x => x.NameId is not null)
            .ToLookup(x => Person(x.NameId!.Value), x => (x.CopyOf, Last: x.LastOrBusinessName, First: x.FirstName, Middle: x.MiddleName, Born: x.DateOfBirth));
        NamedPerson Named(Guid person) => NamedWithout(person, new HashSet<Guid>());
        // The same without what the arrests and citations of these ids copied.
        NamedPerson NamedWithout(Guid person, IReadOnlySet<Guid> records)
        {
            var copies = onTheReport[person].Where(x => x.CopyOf is not { } id || !records.Contains(id)).ToList();
            var name = names.GetValueOrDefault(person);
            return new(
                [.. copies.Select(c => (c.Last, c.First, c.Middle)), .. name is not null
                    ? name.Aliases.Select(a => ((string?)a.Last, a.First, a.Middle)).Prepend((name.LastOrBusinessName, name.FirstName, name.MiddleName)) : []],
                [.. Births(null, name), .. copies.Select(c => c.Born)]);
        }
        static NamedPerson Copy(ReleaseDecideReads.SnapshotFacts s) => new([(s.LastOrBusinessName, s.FirstName, s.MiddleName)], [s.DateOfBirth]);

        // An arrest or a citation of the person another report's order names is under that order on every report it is on: that report's
        // own copy withholds it, and to print it here would tell what the order keeps from the public. One of somebody else is not.
        // Where nobody can say whose the order or the record is, it counts as theirs (fails closed).
        bool IsUnder(IReadOnlyList<Guid> ordered, Guid? nameId, ReleaseDecideReads.SnapshotFacts? copy)
        {
            var theirs = ordered.Select(Person).ToHashSet();
            var person = nameId is { } id ? Named(Person(id)) : copy is null ? null : Copy(copy);
            return theirs.Count == 0 || person is null || (nameId is { } own && theirs.Contains(Person(own))) || theirs.Any(o => Named(o).CanBe(person));
        }
        var reportsUnderOrder = new HashSet<Guid>();
        foreach (var other in elsewhere)
        {
            var (nameId, copy) = arrests.FirstOrDefault(a => a.Id == other.RecordId) is { } arrest
                ? (arrest.NameId, arrestSnapshots.GetValueOrDefault(arrest.Id))
                : (citations.First(c => c.Id == other.RecordId).DefendantNameId, citationSnapshots.GetValueOrDefault(other.RecordId));
            if (!IsUnder(other.NameIds, nameId, copy))
                continue;
            nondisclosedRecords.Add(other.RecordId);
            reportsUnderOrder.Add(other.IncidentId);
        }

        // Which of them the caller can open: another mark, their scope or their permissions can close one that the order's own mark does not.
        reportsUnderOrder.UnionWith(nondisclosedRecords);
        var openable = await OpenableAsync(db, access, reportsUnderOrder, cancellationToken);
        // And the sealed ones, for everybody but the custodian of records: no copy can be made then (D26), and no question or part of it may
        // say which record is why.
        HashSet<Guid> closedBySeal = marks.Values.All(m => (m & (int)RecordRestrictions.Sealed) == 0) ? []
            : await db.RestrictedRecords.SealsClosedTo(access).Where(id => recordIds.Contains(id)).ToHashSetAsync(cancellationToken);
        bool IsHidden(Guid recordId) => closedBySeal.Contains(recordId) || (nondisclosedRecords.Contains(recordId) && !openable.Contains(recordId));
        result.NamesOrders = access.Qualifies.HasFlag(RecordRestrictions.Nondisclosed) && reportsUnderOrder.All(openable.Contains);

        // ---- Each person's protection, decided from every involvement that is not an offender's ----
        var guardOf = new Dictionary<Guid, Guard>();
        var pseudonymOf = new Dictionary<Guid, string>();
        foreach (var pseudonym in pseudonyms)
        {
            pseudonymOf[Person(pseudonym.NameId)] = pseudonym.Pseudonym;
            if (involvements.FirstOrDefault(x => x.Id == pseudonym.InvolvementId) is { } current)
                pseudonymOf[Person(current.NameId)] = pseudonym.Pseudonym;
        }
        void Raise(Guid person, Guard guard)
        {
            if (guard > guardOf.GetValueOrDefault(person))
                guardOf[person] = guard;
        }
        var mayBeTold = new HashSet<Guid>();
        foreach (var person in pseudonymOf.Keys)
            Raise(person, Guard.Pseudonym);
        // A person whose name record is held for a court order (roadmap 1.20, D29) is named to nobody outside, whatever part they
        // had in a report that stays.
        var people = nameIds.Concat(nameIds.Select(Person)).Distinct().ToList();
        foreach (var nameId in people.Except(await db.NotHeldForCourtOrderAsync(people, cancellationToken)))
            Raise(Person(nameId), Guard.HeldForCourtOrder);

        foreach (var x in involvements)
        {
            var role = roles.GetValueOrDefault(x.RoleId);
            if (role == "Deceased")
                result.HasDeceased = true;
            var person = Person(x.NameId);
            var name = NameOf(x.NameId);
            var isOffender = role is null || !VictimPseudonyms.NonOffenderRoles.Contains(role);
            var births = BirthsOf(x.NameId, x.Snapshot?.DateOfBirth);
            DateTime?[] dates = [x.InvolvedOn?.Date, occurred];
            var key = $"person.{x.Id}";

            if (IsBusiness(x.Snapshot?.NameType, name))
                continue;
            if (isOffender)
            {
                // D12(a): a juvenile in an offender role makes the report unreleasable; an unknown age needs the clerk.
                switch (AgeStatus(births, dates, x.EstimatedAgeLow, x.EstimatedAgeHigh, adultAge))
                {
                    case Age.Under:
                        result.Refusal = ReleaseRefusals.Juvenile;
                        break;
                    case Age.Unknown:
                        result.RequiredConfirmations.Add(new(key, "A person in an offender role"));
                        result._byInvolvement[x.Id] = new((ReleaseProtection.NeedsAgeConfirmation, key,
                            "This person's age at the time is unknown: confirm they were not a juvenile."), null);
                        break;
                }
                continue;
            }
            // D12(b), (c): a child in any other role is protected; an unknown age needs the clerk's confirmation.
            switch (AgeStatus(births, dates, x.EstimatedAgeLow, x.EstimatedAgeHigh, childAge))
            {
                case Age.Under:
                    Raise(person, Guard.Child);
                    break;
                case Age.Unknown:
                    Raise(person, Guard.AgeUnknown);
                    mayBeTold.Add(person);
                    break;
            }
        }

        foreach (var x in onRecords.Where(x => !held.Contains(x.OwnerId)))
        {
            var role = roles.GetValueOrDefault(x.RoleId);
            var name = NameOf(x.NameId);
            if (IsBusiness(x.Snapshot?.NameType, name))
                continue;
            var onArrest = x.OwnerType == InvolvementOwnerTypes.Arrest;
            var arrest = onArrest ? arrests.FirstOrDefault(a => a.Id == x.OwnerId) : null;
            var citation = onArrest ? null : citations.FirstOrDefault(c => c.Id == x.OwnerId);
            var recordDeleted = arrest?.IsDeleted ?? citation?.IsDeleted ?? true;
            DateTime?[] dates = [x.InvolvedOn?.Date, arrest?.ArrestedAt.Date ?? citation?.IssueDate.Date, occurred, OffenseOf(arrest?.Id)];
            var births = BirthsOf(x.NameId, x.Snapshot?.DateOfBirth);
            if (role is null || !VictimPseudonyms.NonOffenderRoles.Contains(role))
            {
                switch (AgeStatus(births, dates, x.EstimatedAgeLow, x.EstimatedAgeHigh, adultAge))
                {
                    case Age.Under:
                        result.Refusal = ReleaseRefusals.Juvenile;
                        break;
                    case Age.Unknown when !recordDeleted:
                        result.RequiredConfirmations.Add(new($"{(onArrest ? "arrest" : "citation")}.{x.OwnerId}.involvement.{x.Id}",
                            onArrest ? "A person in an offender role on a linked arrest" : "A person in an offender role on a linked citation",
                            IsHidden: IsHidden(x.OwnerId)));
                        break;
                }
                continue;
            }
            switch (AgeStatus(births, dates, x.EstimatedAgeLow, x.EstimatedAgeHigh, childAge))
            {
                case Age.Under:
                    Raise(Person(x.NameId), Guard.Child);
                    break;
                case Age.Unknown:
                    Raise(Person(x.NameId), Guard.AgeUnknown);
                    if (!IsHidden(x.OwnerId))
                        mayBeTold.Add(Person(x.NameId));
                    break;
            }
        }

        // Before the next guard, which would hide from the blotter that the person is a child or has a pseudonym.
        result.NoteGuards(guardOf, mayBeTold);

        // ---- An order of nondisclosure (3.3 D15): whom the order names on the report, and whose arrest or citation is under one ----
        // The order's words are for who can open every record under one here; anybody else is told only that the law protects the person (D25).
        var nondisclosure = ReleaseReasons.NondisclosureFor(p.State).Code;
        var wholeNote = result.NamesOrders ? NondisclosedNote : WholeNote;
        var whole = new PersonGuard((ReleaseProtection.Withheld, null, wholeNote), null, nondisclosure);
        var nondisclosed = onOrders.Select(x => x.NameId)
            .Concat(arrests.Where(a => nondisclosedRecords.Contains(a.Id)).Select(a => a.NameId).OfType<Guid>())
            .Concat(citations.Where(c => nondisclosedRecords.Contains(c.Id)).Select(c => c.DefendantNameId).OfType<Guid>())
            .Select(Person).ToHashSet();
        // The same person can be on the report under a second name record that nobody has merged, or on an arrest that points at
        // none: one with their name is them, unless a date of birth says otherwise.
        var unnamed = arrests.Where(a => a.NameId is null).Select(a => (a.Id, Snapshot: arrestSnapshots.GetValueOrDefault(a.Id)))
            .Where(a => a.Snapshot is not null)
            .Select(a => (a.Id, Person: Copy(a.Snapshot!)))
            .ToList();
        var ordered = nondisclosed.Select(Named)
            .Concat(unnamed.Where(a => nondisclosedRecords.Contains(a.Id)).Select(a => a.Person))
            .Concat(citations.Where(c => c.DefendantNameId is null && nondisclosedRecords.Contains(c.Id)).Select(c => citationSnapshots.GetValueOrDefault(c.Id))
                .OfType<ReleaseDecideReads.SnapshotFacts>().Select(Copy))
            .ToList();
        nondisclosed.UnionWith(onTheReport.Select(x => x.Key)
            .Where(person => !nondisclosed.Contains(person) && !IsBusiness(null, names.GetValueOrDefault(person)) && ordered.Any(Named(person).CanBe)).ToList());
        var unnamedNondisclosed = unnamed.Where(a => nondisclosedRecords.Contains(a.Id) || ordered.Any(a.Person.CanBe)).Select(a => a.Id).ToHashSet();
        foreach (var person in nondisclosed)
            Raise(person, Guard.Nondisclosed);
        // The pseudonym a person's details are replaced by in a text, or the code they are withheld under.
        (string? Pseudonym, string? Under) Terms(Guid person) => guardOf.GetValueOrDefault(person) == Guard.Nondisclosed
            ? (null, nondisclosure)
            : (pseudonymOf.GetValueOrDefault(person), null);

        // Everybody else whose name is on the copy or can be in its text: by the entries that stand, and apart from them by the other records
        // read above. Not one who can be a protected person under another name record, nor the person of a record that is held, whose own names
        // are withheld below. Nor the person of a sealed one, for anybody: no copy can be made while the seal stands, and a word marked as somebody
        // else's too would tell a preparer whom the closed record is about (3.3 D25).
        var sealedRecords = marks.Where(m => (m.Value & (int)RecordRestrictions.Sealed) != 0).Select(m => m.Key).ToHashSet();
        var standing = arrests.Where(a => !a.IsDeleted && arrestIds.Contains(a.Id)).Select(a => a.Id)
            .Concat(citations.Where(c => !c.IsDeleted).Select(c => c.Id)).Except(held).Except(sealedRecords).ToHashSet();
        bool IsFormer(Guid id) => !standing.Contains(id) && !sealedRecords.Contains(id);
        var ofHeld = ofRecords.Where(r => held.Contains(r.Id)).Select(r => r.NameId).OfType<Guid>().Select(Person).ToHashSet();

        // An arrest or a citation that was made of somebody else on the report, and corrected since to a victim who has a pseudonym, keeps its copy of
        // the other person, who is not to be written as the victim. Whom the copy is of counts from here on: for the ages and the orders above it stays
        // the copy of whoever the record names, too.
        var ofVictims = ofRecords.Where(r => r.Copy is not null && r.NameId is { } id && guardOf.GetValueOrDefault(Person(id)) == Guard.Pseudonym)
            .ToLookup(r => Person(r.NameId!.Value), r => (r.Id, r.NameId, r.Copy));
        var guardedPeople = guardOf.Where(g => g.Value != Guard.None).Select(g => g.Key).ToList();
        var corrected = await CorrectedCopies.LoadAsync(db, incident.JurisdictionId, guardedPeople, ofVictims.SelectMany(v => v).Select(r => (r.NameId, r.Copy)), cancellationToken);
        // Somebody only listed on an arrest or a citation is not enough, as on the prints.
        var present = involvements.Select(x => x.NameId).Concat(ofRecords.Where(r => standing.Contains(r.Id)).Select(r => r.NameId).OfType<Guid>())
            .Select(Person).Except(ofHeld).ToHashSet();
        var ofOthers = corrected.OfOthers(guardedPeople.Select(person =>
            new CorrectedCopies.ProtectedPerson(person, pseudonymOf.ContainsKey(person), ofVictims[person].Select(r => (r.Id, r.Copy!)).ToList())).ToList(), present);
        var copiesOfOthers = ofOthers.Keys.ToHashSet();

        // What the records of whoever is withheld said of them before (roadmap 1.29, D17). It is read behind every age and every order decided above, and only finds and
        // withholds: a date of birth once typed as a child's would make an adult a juvenile for good.
        var earlier = await EarlierDetails.ReadAsync(db, await EarlierDetails.RecordsOfAsync(db, guardedPeople.Concat(ofHeld), cancellationToken), cancellationToken);

        var guarded = guardedPeople.Select(person => (Now: NamedWithout(person, copiesOfOthers), Before: earlier.GetValueOrDefault(person, EarlierDetails.None))).ToList();
        var guardedWords = guardedPeople.Zip(guarded, (person, known) => (Person: person, Words: WordsOf(known.Now))).ToList();
        IEnumerable<NamedPerson> Others(IEnumerable<Guid> entries, Func<Guid, bool> counts) =>
            entries.Concat(onRecords.Where(x => counts(x.OwnerId)).Select(x => x.NameId))
                .Concat(ofRecords.Where(r => counts(r.Id)).Select(r => r.NameId).OfType<Guid>())
                .Select(Person).Distinct()
                .Where(person => guardOf.GetValueOrDefault(person) == Guard.None && !ofHeld.Contains(person)).Select(Named)
                .Concat(unnamed.Where(a => counts(a.Id) && !unnamedNondisclosed.Contains(a.Id)).Select(a => a.Person))
                .Concat(citations.Where(c => c.DefendantNameId is null && counts(c.Id) && !nondisclosedRecords.Contains(c.Id))
                    .Select(c => citationSnapshots.GetValueOrDefault(c.Id)).OfType<ReleaseDecideReads.SnapshotFacts>().Select(Copy))
                .Where(other => !guarded.Any(known => other.CanBe(known.Now)));
        // Whoever else is withheld by name: the person of a held record, and of one under an order that points at no name record.
        var alsoWithheld = ofHeld.Select(Named)
            .Concat(unnamed.Where(a => held.Contains(a.Id) || unnamedNondisclosed.Contains(a.Id)).Select(a => a.Person))
            .Concat(citations.Where(c => c.DefendantNameId is null && (held.Contains(c.Id) || nondisclosedRecords.Contains(c.Id)))
                .Select(c => citationSnapshots.GetValueOrDefault(c.Id)).OfType<ReleaseDecideReads.SnapshotFacts>().Select(Copy))
            .ToList();
        // The name of whoever can be one of those withheld, by what their records said before, can be either's, and stays nowhere.
        bool IsPerhapsGuarded(NamedPerson other) => guarded.Any(known => known.Now.IsPerhaps(other, known.Before));
        result.AddOthers(Others(involvements.Select(x => x.NameId), standing.Contains).ToList(), result._wordsOfOthers, alsoWithheld, IsPerhapsGuarded);
        result.AddOthers(Others([], IsFormer).ToList(), result._wordsOfFormer, alsoWithheld, IsPerhapsGuarded);
        if (writers is not null)
        {
            var officers = await db.OfficersOfRecord.AsNoTracking().Where(o => o.OwnerId == incidentId || recordIds.Contains(o.OwnerId))
                .Select(o => new { o.OwnerId, o.Name }).ToListAsync(cancellationToken);
            result.AddOfficers(writers.Concat(officers.Where(o => o.OwnerId == incidentId || standing.Contains(o.OwnerId)).Select(o => o.Name)), result._wordsOfOthers);
            result.AddOfficers(officers.Where(o => o.OwnerId != incidentId && IsFormer(o.OwnerId)).Select(o => o.Name), result._wordsOfFormer);
        }

        // ---- The protection applied to every involvement of a protected person, whatever its role ----
        var addresses = new Dictionary<Guid, string?>();
        void ProtectAddress(string address, string? under)
        {
            foreach (var line in AddressLines.Of(address))
            {
                result.AddTerms([line], null, under);
                Protect(result._protectedStreetLines, Printing.PrintPseudonyms.NormaliseStreet(line), under);
            }
        }
        void ProtectAddresses(ReleaseDecideReads.SnapshotFacts snapshot, string? under)
        {
            foreach (var address in snapshot.Addresses)
                ProtectAddress(address, under);
            foreach (var location in snapshot.LocationIds)
                Protect(addresses, location, under);
        }
        foreach (var x in involvements)
        {
            var person = Person(x.NameId);
            var guard = guardOf.GetValueOrDefault(person);
            if (guard == Guard.None)
                continue;
            var (pseudonym, under) = Terms(person);
            var key = $"person.{x.Id}";
            result._byInvolvement[x.Id] = guard switch
            {
                Guard.Nondisclosed => whole,
                Guard.Pseudonym => new((ReleaseProtection.Withheld, null, "A victim pseudonym is on file: identifying details are withheld."), pseudonym),
                Guard.HeldForCourtOrder => new((ReleaseProtection.Withheld, null, HeldNote), null),
                Guard.Child => new((ReleaseProtection.Withheld, null, "A child at the time: identifying details are withheld."), null),
                // On the report in a role that protects a child, with no age known: the stricter question, with its own
                // key, so a "not a juvenile" answer for an offender role (person.{id}) never answers it.
                _ => new((ReleaseProtection.NeedsAgeConfirmation, key + ".child",
                    "This person's age at the time is unknown: confirm they were not a child."), null),
            };
            result.AddPersonTerms(x.Snapshot?.NameType, x.Snapshot?.LastOrBusinessName, x.Snapshot?.FirstName, x.Snapshot?.MiddleName, pseudonym, under);
            result.AddPhone(x.Snapshot?.Phone, under);
            if (x.Snapshot?.Address is { Length: > 0 } address)
                ProtectAddress(address, under);
        }
        foreach (var x in onRecords.Where(x => guardOf.GetValueOrDefault(Person(x.NameId)) != Guard.None))
        {
            var (pseudonym, under) = Terms(Person(x.NameId));
            result.AddPersonTerms(x.Snapshot?.NameType, x.Snapshot?.LastOrBusinessName, x.Snapshot?.FirstName, x.Snapshot?.MiddleName, pseudonym, under);
            result.AddPhone(x.Snapshot?.Phone, under);
            if (x.Snapshot?.Address is { Length: > 0 } address)
                ProtectAddress(address, under);
        }
        foreach (var (recordId, nameId) in arrests.Select(a => (a.Id, a.NameId)).Concat(citations.Select(c => (c.Id, c.DefendantNameId))).Where(r => held.Contains(r.Id)))
        {
            if ((arrestSnapshots.GetValueOrDefault(recordId) ?? citationSnapshots.GetValueOrDefault(recordId)) is { } snapshot)
                result.AddPersonTerms(snapshot.NameType, snapshot.LastOrBusinessName, snapshot.FirstName, snapshot.MiddleName, null);
            if (NameOf(nameId) is { } name)
            {
                result.AddPersonTerms(name.NameType, name.LastOrBusinessName, name.FirstName, name.MiddleName, null);
                result.AddFormerNames(name.NameType, earlier.GetValueOrDefault(Person(nameId!.Value), EarlierDetails.None).Names, [.. guardedWords.Select(g => g.Words)], now: name);
            }
        }
        void ProtectCopy(Guid person, ReleaseDecideReads.SnapshotFacts copy, bool isNamed)
        {
            if (guardOf.GetValueOrDefault(person) == Guard.None)
                return;
            var (pseudonym, under) = Terms(person);
            if (isNamed)
                result.AddPersonTerms(copy.NameType, copy.LastOrBusinessName, copy.FirstName, copy.MiddleName, pseudonym, under);
            result.AddBirth(copy.DateOfBirth, under);
            foreach (var phone in copy.Phones)
                result.AddPhone(phone, under);
            ProtectAddresses(copy, under);
        }
        foreach (var (recordId, nameId, copy) in ofRecords.Where(r => r.NameId is not null && r.Copy is not null))
        {
            var other = ofOthers.GetValueOrDefault(recordId);
            ProtectCopy(Person(nameId!.Value), other?.LeftToVictim ?? copy!, isNamed: other is null);
            if (other is not null)
                ProtectCopy(other.Person, copy!, isNamed: true);
        }
        // One under an order of nondisclosure that points at no name record still says who it was about.
        foreach (var snapshot in arrests.Where(a => unnamedNondisclosed.Contains(a.Id)).Select(a => arrestSnapshots.GetValueOrDefault(a.Id))
                     .Concat(citations.Where(c => c.DefendantNameId is null && nondisclosedRecords.Contains(c.Id)).Select(c => citationSnapshots.GetValueOrDefault(c.Id)))
                     .OfType<ReleaseDecideReads.SnapshotFacts>())
        {
            result.AddPersonTerms(snapshot.NameType, snapshot.LastOrBusinessName, snapshot.FirstName, snapshot.MiddleName, null, nondisclosure);
            result.AddBirth(snapshot.DateOfBirth, nondisclosure);
            foreach (var phone in snapshot.Phones)
                result.AddPhone(phone, nondisclosure);
            ProtectAddresses(snapshot, nondisclosure);
        }
        foreach (var (person, guard) in guardOf.Where(g => g.Value != Guard.None))
        {
            result._protectedPeople.Add(person);
            var (pseudonym, under) = Terms(person);
            // Every date of birth recorded for the person, the name record's and each copy a record made, in the forms free
            // text writes one (roadmap 1.27 PR 3, the owner's ruling of 7 December 2026 on #569, question 3; D15).
            foreach (var birth in NamedWithout(person, copiesOfOthers).Births)
                result.AddBirth(birth, under);
            // And what their records said before, a name that was typed wrong too: the text has it as it was typed.
            var before = earlier.GetValueOrDefault(person, EarlierDetails.None);
            result.AddFormerNames(names.GetValueOrDefault(person)?.NameType, before.Names, [.. guardedWords.Where(g => g.Person != person).Select(g => g.Words)], under, names.GetValueOrDefault(person));
            foreach (var birth in before.Births)
                result.AddBirth(birth, under);
            foreach (var phone in before.Phones)
                result.AddPhone(phone, under);
            foreach (var location in before.LocationIds)
                Protect(addresses, location, under);
            foreach (var address in before.Addresses)
                ProtectAddress(address, under);
            if (names.GetValueOrDefault(person) is not { } name)
                continue;
            result.AddPersonTerms(name.NameType, name.LastOrBusinessName, name.FirstName, name.MiddleName, pseudonym, under);
            foreach (var alias in name.Aliases)
                result.AddPersonTerms(name.NameType, alias.Last, alias.First, alias.Middle, pseudonym, under);
            foreach (var phone in name.Phones)
                result.AddPhone(phone, under);
            foreach (var location in name.AddressLocationIds)
                Protect(addresses, location, under);
        }
        // The record itself, whatever its text: a home with no words that find it ("Trailer behind the barn") has no line below.
        foreach (var (location, under) in addresses)
            Protect(result._protectedAddressIds, location, under);
        foreach (var address in await ReleaseDecideReads.StreetLinesAsync(db, access, addresses.Keys.ToList(), cancellationToken))
        {
            var under = addresses[address.Id];
            Protect(result._protectedStreetLines, Printing.PrintPseudonyms.NormaliseStreet(address.StreetLine), under);
            result.AddTerms([address.StreetLine], null, under);
        }

        // ---- Linked arrests and citations: a juvenile refuses the copy (D12(a)); a protected person stays protected ----
        foreach (var arrest in arrests.Where(a => !held.Contains(a.Id)))
        {
            var name = NameOf(arrest.NameId);
            var snapshot = arrestSnapshots.GetValueOrDefault(arrest.Id);
            var births = BirthsOf(arrest.NameId, snapshot?.DateOfBirth);
            result._readArrests.Add(arrest.Id);
            var isTold = !arrest.IsDeleted && !closedBySeal.Contains(arrest.Id);
            if (isTold)
                result.ArrestIds.Add(arrest.Id);
            if (isTold && arrestIds.Contains(arrest.Id))
                result.ArrestsOnReport.Add(arrest.Id);
            var guard = arrest.NameId is { } id ? guardOf.GetValueOrDefault(Person(id)) : Guard.None;
            // Whatever the arrest is of, a business's too.
            if (guard == Guard.Nondisclosed || nondisclosedRecords.Contains(arrest.Id) || unnamedNondisclosed.Contains(arrest.Id))
            {
                result._byArrest[arrest.Id] = whole;
                if (isTold && arrestIds.Contains(arrest.Id))
                    result.ArrestsUnderOrder.Add(arrest.Id);
            }
            if (IsBusiness(snapshot?.NameType, name))
                continue;
            var key = RecordKey("arrest", arrest.Id, arrest.NameId);
            // The Juvenile mark counts every report the arrest is linked to; the dates here are this report's, the arrest's and its charges'.
            var status = (marks.GetValueOrDefault(arrest.Id) & (int)RecordRestrictions.Juvenile) != 0 ? Age.Under
                : AgeStatus(births, [arrest.ArrestedAt.Date, occurred, OffenseOf(arrest.Id)], null, null, adultAge);
            if (status == Age.Under)
                result.Refusal = ReleaseRefusals.Juvenile;
            else if (status == Age.Unknown && !arrest.IsDeleted)
                result.RequiredConfirmations.Add(new(key, "An arrested person", IsHidden: IsHidden(arrest.Id)));

            if (result._byArrest.ContainsKey(arrest.Id))
                continue;
            result._byArrest[arrest.Id] = guard switch
            {
                Guard.Pseudonym => new((ReleaseProtection.Withheld, null, "A victim pseudonym is on file: identifying details are withheld."),
                    pseudonymOf.GetValueOrDefault(Person(arrest.NameId!.Value))),
                Guard.HeldForCourtOrder => new((ReleaseProtection.Withheld, null, HeldNote), null),
                Guard.Child => new((ReleaseProtection.Withheld, null, "A child at the time: identifying details are withheld."), null),
                // On the report in a role that protects a child, with no age known: the stricter question (D12(b), (c)).
                Guard.AgeUnknown => new((ReleaseProtection.NeedsAgeConfirmation, key + ".child",
                    "This person is on the report in a role that protects a child, and their age is unknown: confirm they were not a child."), null),
                _ when status == Age.Unknown => new((ReleaseProtection.NeedsAgeConfirmation, key,
                    "This person's age at the arrest is unknown: confirm they were not a juvenile."), null),
                _ => Open,
            };
        }
        foreach (var citation in citations.Where(c => !held.Contains(c.Id)))
        {
            var name = NameOf(citation.DefendantNameId);
            var snapshot = citationSnapshots.GetValueOrDefault(citation.Id);
            if (IsBusiness(snapshot?.NameType, name))
                continue;
            switch (AgeStatus(BirthsOf(citation.DefendantNameId, snapshot?.DateOfBirth), [citation.IssueDate.Date, occurred], null, null, adultAge))
            {
                case Age.Under:
                    result.Refusal = ReleaseRefusals.Juvenile;
                    break;
                case Age.Unknown when !citation.IsDeleted:
                    result.RequiredConfirmations.Add(new(RecordKey("citation", citation.Id, citation.DefendantNameId), "A cited person",
                        IsHidden: IsHidden(citation.Id)));
                    break;
            }
        }

        // A juvenile's refusal stands before these: the blotter asks for it by its code.
        if (releaseRules.ContainsValue(ReleaseRestrictionRule.Refuse))
            result.Refusal ??= ReleaseRefusals.Restricted;
        else if (incidentNondisclosed)
        {
            // Whom the order keeps from the public has to be somebody the report has. One it no longer has can be on it under a
            // name record of another, whom the copy would show. The person of an arrest under an order of its own does not answer for
            // the report's.
            var onReport = involvements.Select(x => x.NameId).Concat(onRecords.Select(x => x.NameId))
                .Concat(arrests.Select(a => a.NameId).OfType<Guid>()).Concat(citations.Select(c => c.DefendantNameId).OfType<Guid>())
                .Select(Person).ToHashSet();
            if (!onOrders.Any(x => onReport.Contains(Person(x.NameId))) || onOrders.Any(x => x.OfReport && !onReport.Contains(Person(x.NameId))))
                result.Refusal ??= ReleaseRefusals.Nondisclosed;
        }
        return result;
    }

    /// <summary>Which of the report, its arrests and its citations the caller can open, as their own screens decide it.</summary>
    private static async Task<IReadOnlySet<Guid>> OpenableAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlySet<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0
            ? new HashSet<Guid>()
            : (await db.Incidents.AsNoTracking().WhereVisibleTo(access).Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken))
                .Concat(await db.Arrests.AsNoTracking().WhereVisibleTo(access).Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken))
                .Concat(await db.Citations.AsNoTracking().WhereVisibleTo(access).Where(c => ids.Contains(c.Id)).Select(c => c.Id).ToListAsync(cancellationToken))
                .ToHashSet();

    /// <summary>
    /// What the law protects on an arrest linked to no incident, for the media blotter (roadmap 1.21, D39): the arrestee and
    /// everyone on the arrest, read to decide, by the rules <see cref="LoadAsync"/> applies to a linked arrest. A juvenile
    /// arrestee or a juvenile in an offender role sets <see cref="Refusal"/>; a child in any other role sets
    /// <see cref="HasChildOrPseudonym"/>; an unknown age is in <see cref="UnknownAges"/>. Fails closed: an arrest that cannot
    /// be read throws.
    /// </summary>
    public static async Task<ReleaseProtections> LoadForArrestAsync(IApplicationDbContext db, Guid arrestId, ReportPrinter p, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var result = new ReleaseProtections();
        var adultAge = p.AdultCriminalAge;
        var childAge = Math.Max(p.State.ChildVictimAge, adultAge);

        var arrest = await db.Arrests.AsNoTracking().ReadToDecide(access)
            .Where(a => a.Id == arrestId)
            .Select(a => new { a.Id, a.NameId, a.ArrestedAt, a.IsDeleted })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("The protections on this arrest cannot be read.");
        var snapshot = (await ReleaseDecideReads.ArrestSnapshotsAsync(db, access, [arrestId], cancellationToken)).GetValueOrDefault(arrestId);
        DateTime? offense = (await ArrestOffenseDates.EarliestAsync(db, [arrestId], cancellationToken)).TryGetValue(arrestId, out var earliest) ? earliest : null;
        var onArrest = await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Arrest && x.OwnerId == arrestId && x.UnlinkedAtUtc == null && !x.IsDeleted)
            .Select(x => new { x.Id, x.NameId, x.RoleId, x.InvolvedOn, x.EstimatedAgeLow, x.EstimatedAgeHigh, x.Snapshot })
            .ToListAsync(cancellationToken);
        var roleIds = onArrest.Select(x => x.RoleId).Distinct().ToList();
        var roles = await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(x => roleIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Value, cancellationToken);
        var nameIds = onArrest.Select(x => (Guid?)x.NameId).Append(arrest.NameId).OfType<Guid>().Distinct().ToList();
        var (names, survivorOf) = await ReleaseDecideReads.NamesAsync(db, access, nameIds, cancellationToken);
        Guid Person(Guid nameId) => survivorOf.GetValueOrDefault(nameId, nameId);
        ReleaseDecideReads.NameFacts? NameOf(Guid? nameId) => nameId is { } id ? names.GetValueOrDefault(Person(id)) ?? names.GetValueOrDefault(id) : null;

        // Every date of birth the arrest copied for a person counts wherever that person is judged.
        var copied = new Dictionary<Guid, List<DateTime?>>();
        void Copied(Guid? nameId, DateTime? birth)
        {
            if (nameId is not { } id || birth is null)
                return;
            if (!copied.TryGetValue(Person(id), out var list))
                copied[Person(id)] = list = [];
            list.Add(birth);
        }
        foreach (var x in onArrest)
            Copied(x.NameId, x.Snapshot?.DateOfBirth);
        Copied(arrest.NameId, snapshot?.DateOfBirth);
        List<DateTime?> BirthsOf(Guid? nameId, DateTime? birth) =>
            Births(birth, NameOf(nameId)).Concat(nameId is { } id ? copied.GetValueOrDefault(Person(id)) ?? [] : []).ToList();

        var guardOf = new Dictionary<Guid, Guard>();
        foreach (var x in onArrest)
        {
            if (IsBusiness(x.Snapshot?.NameType, NameOf(x.NameId)))
                continue;
            var role = roles.GetValueOrDefault(x.RoleId);
            DateTime?[] dates = [x.InvolvedOn?.Date, arrest.ArrestedAt.Date, offense];
            var births = BirthsOf(x.NameId, x.Snapshot?.DateOfBirth);
            if (role is null || !VictimPseudonyms.NonOffenderRoles.Contains(role))
            {
                switch (AgeStatus(births, dates, x.EstimatedAgeLow, x.EstimatedAgeHigh, adultAge))
                {
                    case Age.Under:
                        result.Refusal = ReleaseRefusals.Juvenile;
                        break;
                    case Age.Unknown when !arrest.IsDeleted:
                        result.RequiredConfirmations.Add(new($"arrest.{arrest.Id}.involvement.{x.Id}", "A person in an offender role on the arrest"));
                        break;
                }
                continue;
            }
            var person = Person(x.NameId);
            var guard = AgeStatus(births, dates, x.EstimatedAgeLow, x.EstimatedAgeHigh, childAge) switch
            {
                Age.Under => Guard.Child,
                Age.Unknown => Guard.AgeUnknown,
                _ => Guard.None,
            };
            if (guard > guardOf.GetValueOrDefault(person))
                guardOf[person] = guard;
        }

        if (!IsBusiness(snapshot?.NameType, NameOf(arrest.NameId)))
        {
            switch (AgeStatus(BirthsOf(arrest.NameId, snapshot?.DateOfBirth), [arrest.ArrestedAt.Date, offense], null, null, adultAge))
            {
                case Age.Under:
                    result.Refusal = ReleaseRefusals.Juvenile;
                    break;
                case Age.Unknown when !arrest.IsDeleted:
                    result.RequiredConfirmations.Add(new(RecordKey("arrest", arrest.Id, arrest.NameId), "An arrested person"));
                    break;
            }
        }
        result.ArrestIds.Add(arrest.Id);
        // Everybody is on this one arrest, which has a row of its own only for whoever may open it.
        result.NoteGuards(guardOf, guardOf.Keys.ToHashSet());
        return result;
    }

    private enum Age { Over, Under, Unknown }

    private static List<DateTime?> Births(DateTime? copied, ReleaseDecideReads.NameFacts? name) =>
        new[] { copied, name?.DateOfBirth }.Concat(name?.OtherDatesOfBirth.Select(d => (DateTime?)d) ?? []).ToList();

    /// <summary>A business is exempt from the age rules only when every record of it says so (fails closed).</summary>
    private static bool IsBusiness(string? copiedType, ReleaseDecideReads.NameFacts? name) =>
        (copiedType is not null || name is not null)
        && (copiedType is null || copiedType == NameTypes.Business)
        && (name is null || name.NameType == NameTypes.Business);

    /// <summary>
    /// Under or over <paramref name="age"/> at the time, by every known date of birth at every date that counts (the
    /// exports' rule, D12: any combination under the age counts as under); without one, an estimate counts only when it
    /// settles the question. No date at the time, or no birth date and no settling estimate: unknown.
    /// </summary>
    private static Age AgeStatus(IReadOnlyCollection<DateTime?> births, IReadOnlyCollection<DateTime?> on, int? estimatedLow, int? estimatedHigh, int age)
    {
        if (births.Any(b => b is not null))
        {
            var dates = on.Where(d => d is not null).ToList();
            if (dates.Count == 0)
                return Age.Unknown;
            return ExportContext.WasJuvenile(births, dates, age) ? Age.Under : Age.Over;
        }
        if (estimatedHigh is { } high && high < age)
            return Age.Under;
        if (estimatedLow is { } low && low >= age)
            return Age.Over;
        return Age.Unknown;
    }

    /// <param name="isPerhapsWithheld">Whether one of them can be somebody withheld, by what is recorded of that person's past: their name stays nowhere then either.</param>
    private void AddOthers(
        IReadOnlyList<NamedPerson> others, HashSet<string> words, IReadOnlyList<NamedPerson> alsoWithheld, Func<NamedPerson, bool>? isPerhapsWithheld = null)
    {
        foreach (var other in others)
        {
            words.UnionWith(other.Names.SelectMany(n => new[] { n.Last, n.First, n.Middle }).SelectMany(Printing.PrintPseudonyms.Words));
            _otherNames.UnionWith(other.Names.Select(n => Printing.PrintPseudonyms.NameKey($"{n.First} {n.Middle} {n.Last}")));
            if (!alsoWithheld.Any(other.CanBe) && isPerhapsWithheld?.Invoke(other) is not true)
                _others.Add((other.Names.Select(n => WordsOf($"{n.First} {n.Middle} {n.Last}")).ToList(),
                    other.Names.SelectMany(n => AsWritten(n.Last, n.First, n.Middle)).ToList()));
        }
    }

    private void AddOfficers(IEnumerable<string> names, HashSet<string> words)
    {
        foreach (var name in names)
        {
            words.UnionWith(Printing.PrintPseudonyms.Words(name));
            _otherNames.Add(Printing.PrintPseudonyms.NameKey(name));
            _others.Add(([WordsOf(name)], [FirstNameFirst(name)]));
        }
    }

    /// <summary>
    /// A name that somebody typed whole, first name first: an officer of another agency entered as "Garcia, John". The other way round it would be found in "he struck
    /// Ms. Garcia, John ran", where the surname is hers. What stands behind the comma of "John Garcia, Jr." and "Garcia, Inc." is no first name.
    /// </summary>
    private static string FirstNameFirst(string name)
    {
        if (name.IndexOf(',') is not (>= 0 and var comma))
            return name;
        var (before, behind) = (name[..comma].Trim(), name[(comma + 1)..].Replace(',', ' ').Trim());
        return !Printing.PrintPseudonyms.Words(behind).All(NotFirstNames.Contains) ? $"{behind} {before}".Trim() : before.Contains(' ') ? before : name;
    }

    private static readonly HashSet<string> NotFirstNames = new(StringComparer.Ordinal)
    {
        "JR", "SR", "II", "III", "IV", "MD", "DDS", "PHD", "ESQ", "INC", "LLC", "LLP", "LP", "LTD", "CO", "CORP", "COMPANY", "CORPORATION", "INCORPORATED", "PC", "PLLC",
    };

    private static HashSet<string> WordsOf(string name) => Printing.PrintPseudonyms.Words(name).ToHashSet(StringComparer.Ordinal);

    /// <summary>Every word of every name that somebody has.</summary>
    private static HashSet<string> WordsOf(NamedPerson person) =>
        person.Names.SelectMany(n => Printing.PrintPseudonyms.Words($"{n.Last} {n.First} {n.Middle}")).ToHashSet(StringComparer.Ordinal);

    /// <summary>Somebody's whole name as a text writes it, first name first: "John Garcia", "John Edward Garcia", "John E. Garcia"; by one of two surnames too.</summary>
    private static IEnumerable<string> AsWritten(string? last, string? first, string? middle)
    {
        if (string.IsNullOrWhiteSpace(last) || string.IsNullOrWhiteSpace(first))
            return [FirstNameFirst((last ?? first ?? string.Empty).Trim())];
        List<string> surnames = [last, .. Printing.PrintPseudonyms.WordsWithin(last)];
        if (surnames.Count > 1)
            surnames.AddRange([string.Join('-', Printing.PrintPseudonyms.Words(last)), string.Join(' ', Printing.PrintPseudonyms.Words(last))]);
        string?[] between = string.IsNullOrWhiteSpace(middle) ? [null] : [null, middle, middle.Trim()[..1]];
        return surnames.SelectMany(surname => between.Select(m => Full(first, m, surname))).OfType<string>();
    }

    /// <summary>
    /// The name whole, each part of it, and the words of a compound part (<see cref="Printing.PrintPseudonyms.WordsWithin"/>, which the internal
    /// prints replace), in any case though one can be an ordinary word ("White"), as a name of one word is. Not such a word that somebody else on
    /// the report has too (<see cref="_wordsOfOthers"/>); it is found all the same beside the rest of the name (<see cref="ShortForms"/>). A whole
    /// part that somebody else has too is withheld without the pseudonym (<see cref="PartTerms"/>).
    /// </summary>
    /// <param name="nameType">A business is only its whole name: "house" does not say that it is Harbor House.</param>
    /// <param name="former">How a term of a name that they had before is looked for (<see cref="AddFormerNames"/>); null for a name they have.</param>
    private void AddPersonTerms(
        string? nameType, string? last, string? first, string? middle, string? pseudonym, string? under = null, Func<ProtectedTerm, ProtectedTerm>? former = null)
    {
        string?[] parts = [last, first, middle];
        _protectedWords.UnionWith(parts.SelectMany(Printing.PrintPseudonyms.Words).Where(w => w.Length > 1));
        if (Printing.PrintPseudonyms.Words(first).FirstOrDefault() is { Length: 1 } initial)
            _protectedInitials.Add(initial[0]);
        var within = TermsOf(parts.SelectMany(Printing.PrintPseudonyms.WordsWithin), pseudonym, under).ToList();
        _wordsWithinNames.AddRange(within);
        var isPerson = nameType != NameTypes.Business;
        var ofParts = TermsOf(parts, pseudonym, under).SelectMany(PartTerms).ToList();
        var words = ofParts.Concat(within.Where(word => isPerson && !_wordsOfOthers.Contains(word.Text))
            .Select(word => _wordsOfFormer.Contains(word.Text) ? word with { Replacement = null, IsShared = true } : word)).ToList();
        var whole = TermsOf([Full(first, middle, last), Full(first, null, last)], pseudonym, under)
            .Concat(isPerson ? TermsOf(ShortForms(last, first, middle, ofParts.Any(part => part.IsShared)), pseudonym, under) : [])
            .ToList();
        // "Garcia-Lopez" of Garcia Lopez; exact, since its parts are not looked for by themselves.
        if (isPerson && Printing.PrintPseudonyms.WordsWithin(last).Any())
            whole.AddRange(TermsOf([string.Join('-', Printing.PrintPseudonyms.Words(last))], pseudonym, under).Select(joined => MarkShared(joined with { IsExact = true })));
        // Surname first too ("Ventana Marisol"): in any other text its two words are found by themselves.
        var reversed = TermsOf([Full(last, first, middle), Full(last, null, first)], pseudonym, under).ToList();
        if (former is not null)
            (words, whole, reversed) = ([.. words.Select(former)], [.. whole.Select(former)], [.. reversed.Select(former)]);
        Names.AddRange(words.Concat(whole));
        NameWords.AddRange(words);
        WholeNames.AddRange(whole.Concat(reversed));
    }

    /// <summary>
    /// The names that somebody withheld had before (roadmap 1.29, D17), looked for as the ones they have but withheld without the pseudonym. One can be there only because
    /// somebody else was typed on their record by mistake, the suspect of the same report, whom it may list nowhere, and "[A.B.] struck her" for his own name would tell who
    /// the victim is and that they did it. What is a part of a name they have too gives the pseudonym, as it did (<see cref="ReleaseNameFinds.Settled"/>).
    /// </summary>
    /// <param name="beside">The words of the names that each of the others who are withheld has now: a text can mean them by one, so it gives no pseudonym of theirs either.</param>
    /// <param name="now">The name record as it reads now, where its names are looked for too.</param>
    private void AddFormerNames(
        string? nameType, IEnumerable<EarlierName> names, IReadOnlyCollection<HashSet<string>> beside, string? under = null, ReleaseDecideReads.NameFacts? now = null)
    {
        foreach (var former in names)
        {
            // One with the very parts of the name of now in another order, as typed first name for surname, adds nothing: each is looked for as one they have.
            // Looked for as a former one, "Surname, First" would lose the pseudonym that it has under anybody's name.
            if (now is not null && nameType != NameTypes.Business
                    && InAnyOrder(former.Last, former.First, former.Middle).SequenceEqual(InAnyOrder(now.LastOrBusinessName, now.FirstName, now.MiddleName)))
                continue;
            var (last, first, middle) = former.Parts;
            AddPersonTerms(nameType, last, first, middle, pseudonym: null, under, Former);
            if (former.Parts == (former.Last, former.First, former.Middle))
                continue;
            // A word that says of nobody who they are ("Child") is found in the whole name alone.
            List<ProtectedTerm> Whole(IEnumerable<string?> values) => TermsOf(values, pseudonym: null, under).Select(name => Former(name with { IsExact = true })).ToList();
            var whole = Whole(Printing.PrintPseudonyms.FullForms(former.Last, former.First, former.Middle));
            Names.AddRange(whole);
            // Without the comma too, where a place is called after them.
            WholeNames.AddRange(whole.Concat(Whole([Full(former.Last, former.First, former.Middle), Full(former.Last, null, former.First)])));
        }

        ProtectedTerm Former(ProtectedTerm term) => AsFormer(term, beside);
    }

    private static IEnumerable<string> InAnyOrder(params string?[] parts) =>
        parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim().ToUpperInvariant()).Order(StringComparer.Ordinal);

    /// <inheritdoc cref="AddFormerNames"/>
    private static ProtectedTerm AsFormer(ProtectedTerm term, IReadOnlyCollection<HashSet<string>> beside) =>
        term with { Replacement = null, IsShared = !beside.Any(words => Printing.PrintPseudonyms.Words(term.Text).All(words.Contains)) };

    /// <summary>
    /// How a surname, first or middle name is looked for. One that somebody else has too, or a part of a hyphenated one that they have, can be about
    /// them, so by itself it is withheld without the pseudonym (<see cref="ProtectedTerm.IsShared"/>), as on the internal prints (the owner's ruling on
    /// #508): "[A.B.] was arrested" for John Garcia would tell that A.B. is a Garcia.
    /// </summary>
    private IEnumerable<ProtectedTerm> PartTerms(ProtectedTerm part)
    {
        var name = MarkShared(part);
        // The finder looks for the parts of a name of one word by itself.
        var hyphened = part.Text.Any(char.IsWhiteSpace) ? [] : part.Text.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.Length >= 2 && p != part.Text).Select(p => MarkShared(part with { Text = p })).ToList();
        return name.IsShared || hyphened.Any(p => p.IsShared) ? [name with { IsExact = hyphened.Count > 0 }, .. hyphened] : [part];
    }

    /// <summary>The term, or the word as one that somebody else has too, where they do.</summary>
    private ProtectedTerm MarkShared(ProtectedTerm term) =>
        Printing.PrintPseudonyms.NameKey(term.Text) is { Length: > 0 } key && _otherNames.Any(name => $" {name} ".Contains($" {key} ", StringComparison.Ordinal))
            ? term with { Replacement = null, IsShared = true }
            : term;

    /// <summary>
    /// What a name is shortened to that still says whose it is, whoever else has one of its words: "Maria Garcia", "Maria E. Garcia",
    /// "Elena Garcia" and "Garcia, Maria" of Maria Elena Garcia Lopez. Nothing where each of its words is found by itself: a name with no compound
    /// part, unless somebody else has one of them (<paramref name="isShared"/>).
    /// Not an initial and a word ("M. Garcia"), which is as likely somebody else's.
    /// </summary>
    private static IEnumerable<string> ShortForms(string? last, string? first, string? middle, bool isShared)
    {
        List<string?> lasts = [last, .. Printing.PrintPseudonyms.WordsWithin(last)];
        List<string?> firsts = [first, .. Printing.PrintPseudonyms.WordsWithin(first)];
        List<string?> seconds = middle?.Trim(' ', '.').Length > 1 ? [middle, .. Printing.PrintPseudonyms.WordsWithin(middle)] : [];
        if (lasts.Count < 2 && firsts.Count < 2 && seconds.Count < 2 && !isShared)
            return [];
        string?[] between = string.IsNullOrWhiteSpace(middle) ? [null] : [null, middle, middle.Trim()[..1]];
        return lasts.SelectMany(surname => firsts.SelectMany(given => between.Select(m => Full(given, m, surname)))
            .Concat(seconds.Select(given => Full(given, null, surname)))
            .Concat(firsts.Concat(seconds).Select(given => Full(surname, null, given)))).OfType<string>();
    }

    private void AddTerms(IEnumerable<string?> values, string? pseudonym, string? under = null)
    {
        foreach (var term in TermsOf(values, pseudonym, under))
            TermsButNames.Add(term);
    }

    private static IEnumerable<ProtectedTerm> TermsOf(IEnumerable<string?> values, string? pseudonym, string? under) =>
        values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => new ProtectedTerm(v!.Trim(), IsPhone: false, pseudonym, WithheldUnder: under));

    /// <summary>A date of birth, found whole in its numeric and written forms (<see cref="ProtectedTerm.IsDate"/>).</summary>
    private void AddBirth(DateTime? birth, string? under)
    {
        if (birth is { } date)
            TermsButNames.Add(new ProtectedTerm(date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                IsPhone: false, null, IsDate: true, WithheldUnder: under));
    }

    private void AddPhone(string? phone, string? under)
    {
        if (!string.IsNullOrWhiteSpace(phone))
            TermsButNames.Add(new ProtectedTerm(phone.Trim(), IsPhone: true, null, WithheldUnder: under));
    }

    private void AddIdentifier(string? value, ReleaseSpanKind kind)
    {
        if (!string.IsNullOrWhiteSpace(value))
            Identifiers.Add((value.Trim(), kind));
    }

    private static string? Full(string? first, string? middle, string? last) =>
        string.IsNullOrWhiteSpace(last) || string.IsNullOrWhiteSpace(first)
            ? null
            : string.Join(' ', new[] { first, middle, last }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));

    /// <summary>Somebody by every name and date of birth the records give them.</summary>
    private sealed record NamedPerson(IReadOnlyList<(string? Last, string? First, string? Middle)> Names, IReadOnlyList<DateTime?> Births)
    {
        /// <summary>
        /// True when the two share a name and no date of birth tells them apart. A first name or a date of birth that one of them
        /// lacks tells nothing (fails closed).
        /// </summary>
        public bool CanBe(NamedPerson other)
        {
            var (births, others) = (Dates(this), Dates(other));
            if (births.Count > 0 && others.Count > 0 && !births.Overlaps(others))
                return false;
            return Names.Any(a => other.Names.Any(b => Key(a.Last) is { Length: > 0 } last && last == Key(b.Last)
                && (Key(a.First), Key(b.First)) is var (first, otherFirst) && (first == otherFirst || first.Length == 0 || otherFirst.Length == 0)));
        }

        /// <summary>
        /// Whether <paramref name="other"/> can be this person by what their records said <paramref name="before"/> (roadmap 1.29, D17), as a print tells it
        /// (<see cref="Printing.PrintPseudonyms.Victim.PerhapsCalled"/>): by a name they had, and a date of birth they have, or none; or by a name they have and a date of
        /// birth they had. It can be somebody else too, who was typed on this record by mistake, so the pseudonym never stands for a name of the other's.
        /// </summary>
        public bool IsPerhaps(NamedPerson other, EarlierDetails before)
        {
            var (births, others) = (Dates(this), Dates(other));
            return ((others.Count == 0 || births.Overlaps(others)) && HasOneOf(before.Names.Select(n => (n.Last, n.First, n.Middle))))
                || (before.Births.Any(others.Contains) && HasOneOf(Names));

            bool HasOneOf(IEnumerable<(string? Last, string? First, string? Middle)> names) => names.Any(a => other.Names.Any(b =>
                Key(a.Last) is { Length: > 0 } last && last == Key(b.Last) && Key(a.First) is { Length: > 0 } first && first == Key(b.First)));
        }

        private static HashSet<DateTime> Dates(NamedPerson person) => person.Births.OfType<DateTime>().Select(d => d.Date).ToHashSet();

        private static string Key(string? value) => Printing.PrintPseudonyms.NameKey(value ?? "");
    }
}

/// <summary>The decide-only reads the protections need beyond <c>AgencyScopeExtensions</c>' overloads.</summary>
internal static class ReleaseDecideReads
{
    public sealed record NameFacts(
        string NameType, string LastOrBusinessName, string? FirstName, string? MiddleName, DateTime? DateOfBirth,
        IReadOnlyList<DateTime> OtherDatesOfBirth, string? DriversLicenseNumber, string? SocialSecurityNumber,
        IReadOnlyList<string> Identifiers, IReadOnlyList<string> Phones, IReadOnlyList<Guid> AddressLocationIds,
        IReadOnlyList<(string Last, string? First, string? Middle)> Aliases)
    {
        /// <summary>True for a record of somebody nobody has identified yet ("Jane Doe").</summary>
        public bool IsUnidentified { get; init; }

        /// <summary>True for a deleted record: whoever it named may be nobody.</summary>
        public bool IsDeleted { get; init; }

        /// <summary>Every number that says who the person is, the FBI's and the agency's too, as <see cref="NumbersOf"/> gives them: to compare two people, not to look for in a text.</summary>
        public IReadOnlyList<string> Numbers { get; init; } = [];
    }

    public sealed record SnapshotFacts(
        string NameType, string LastOrBusinessName, string? FirstName, string? MiddleName, DateTime? DateOfBirth,
        string? DriversLicenseNumber, string? SocialSecurityNumber, IReadOnlyList<string> Phones,
        IReadOnlyList<string> Addresses, IReadOnlyList<Guid> LocationIds)
    {
        /// <summary>The name record the copy was made from. The arrest or citation can name another by now: moving it to another person leaves the copy as it was.</summary>
        public Guid? SourceNameId { get; init; }

        /// <inheritdoc cref="NameFacts.Numbers"/>
        public IReadOnlyList<string> Numbers { get; init; } = [];
    }

    /// <summary>Licence, social security and other numbers in one form: capital letters and digits only.</summary>
    public static IEnumerable<string> NumbersOf(IEnumerable<string?> numbers) =>
        numbers.Select(MatchNormalizer.Identifier).Where(n => n.Length > 0).Distinct();

    /// <summary>The restriction flags of the records that carry any (the marks have no query filter), whatever the caller can open.</summary>
    public static async Task<IReadOnlyDictionary<Guid, int>> MarksAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken) =>
        await db.RestrictedRecords.AsNoTracking().Where(r => recordIds.Contains(r.RecordId) && r.Restrictions != 0)
            .ToDictionaryAsync(r => r.RecordId, r => r.Restrictions, cancellationToken);

    /// <summary>
    /// Whom the carried-out orders of nondisclosure that were not lifted name on a report or on its case (3.3 D15, D20), read whatever the caller may know of
    /// the register: who a report under such an order keeps from the public. The one place that decides it. <c>OfReport</c>: a line
    /// on the report itself names them, not only one on its case, which can be about somebody the report never had. A line whose person's name record another
    /// order removed, or that a later order took out of the report (3.3, PR 10c), names <see cref="Guid.Empty"/>, who is on no report: the report is not released
    /// until the order is lifted.
    /// </summary>
    public static async Task<IReadOnlyList<(Guid NameId, bool OfReport)>> NondisclosedNamesAsync(
        IApplicationDbContext db, RecordAccess access, Guid incidentId, CancellationToken cancellationToken)
    {
        var caseIds = await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => c.IncidentId == incidentId).Select(c => c.Id).ToListAsync(cancellationToken);
        var lines = await db.CourtOrders.AsNoTracking().ReadToDecide(access).WhereNotLifted()
            .SelectMany(o => o.ScopeLines)
            .Where(l => l.Disposition == CourtOrders.Restrict && l.DoneAtUtc != null && l.EndedAs != CourtOrders.EndedAsRemoved
                        && ((l.RecordType == CourtOrders.IncidentRecord && l.RecordId == incidentId)
                            || (l.RecordType == CourtOrders.CaseRecord && caseIds.Contains(l.RecordId))))
            .Select(l => new { NameId = l.PersonNameId ?? Guid.Empty, l.RecordType })
            .ToListAsync(cancellationToken);
        return lines.GroupBy(l => l.NameId).Select(g => (g.Key, g.Any(l => l.RecordType == CourtOrders.IncidentRecord))).ToList();
    }

    /// <summary>
    /// For the arrests and citations of a report: each other report under a carried-out order of nondisclosure that one is on or was made
    /// on, with whom that report's orders name (<see cref="NondisclosedNamesAsync"/>), whatever the caller can open.
    /// </summary>
    /// <param name="madeOn">The arrests that were made on another report, whether or not they are linked to it still.</param>
    public static async Task<IReadOnlyList<(Guid RecordId, Guid IncidentId, IReadOnlyList<Guid> NameIds)>> OtherReportsUnderOrderAsync(
        IApplicationDbContext db, RecordAccess access, Guid incidentId, IReadOnlyCollection<(Guid RecordId, Guid IncidentId)> madeOn,
        IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        if (recordIds.Count == 0)
            return [];
        var others = (await db.IncidentArrestLinks.AsNoTracking().Where(l => recordIds.Contains(l.ArrestId) && l.IncidentId != incidentId)
                .Select(l => new { RecordId = l.ArrestId, l.IncidentId }).ToListAsync(cancellationToken))
            .Concat(await db.IncidentCitationLinks.AsNoTracking().Where(l => recordIds.Contains(l.CitationId) && l.IncidentId != incidentId)
                .Select(l => new { RecordId = l.CitationId, l.IncidentId }).ToListAsync(cancellationToken))
            .Select(l => (l.RecordId, l.IncidentId)).Union(madeOn.Where(m => recordIds.Contains(m.RecordId))).ToList();
        if (others.Count == 0)
            return [];
        var marks = await MarksAsync(db, others.Select(o => o.IncidentId).Distinct().ToList(), cancellationToken);
        var names = new Dictionary<Guid, IReadOnlyList<Guid>>();
        foreach (var report in marks.Where(m => ((RecordRestrictions)m.Value).HasFlag(RecordRestrictions.Nondisclosed)).Select(m => m.Key))
            names[report] = (await NondisclosedNamesAsync(db, access, report, cancellationToken)).Select(n => n.NameId).ToList();
        return others.Where(o => names.ContainsKey(o.IncidentId)).Select(o => (o.RecordId, o.IncidentId, names[o.IncidentId])).ToList();
    }

    /// <summary>How many merges a name is followed through; a chain longer than this is a data fault and stops there.</summary>
    private const int MaxMerges = 10;

    /// <summary>
    /// The names' facts, each merged name's survivor included, and which name each was merged into (followed to the
    /// end of the chain). A merged name's dates of birth count for its survivor too: either could be the true one.
    /// </summary>
    /// <param name="closedSources">
    /// Of the records asked about, those that give no date of birth here, for a caller to whom the answer would tell of one (a court order's search).
    /// Without it every date of birth counts, wherever it was learned.
    /// </param>
    public static async Task<(IReadOnlyDictionary<Guid, NameFacts> Names, IReadOnlyDictionary<Guid, Guid> SurvivorOf)> NamesAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> ids, CancellationToken cancellationToken,
        Func<IReadOnlyList<Guid>, Task<IReadOnlySet<Guid>>>? closedSources = null)
    {
        var facts = new Dictionary<Guid, NameFacts>();
        var mergedInto = new Dictionary<Guid, Guid>();
        var wanted = ids.ToHashSet();
        for (var round = 0; round <= MaxMerges && wanted.Count > 0; round++)
        {
            var batch = wanted.ToList();
            var rows = await db.Names.AsNoTracking().ReadToDecide(access)
                .Where(n => batch.Contains(n.Id))
                .Select(n => new
                {
                    n.Id, n.MergedIntoNameId, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth,
                    n.DriversLicenseNumber, n.SocialSecurityNumber, n.PrimaryPhone, n.WorkPhone, n.OtherPhone,
                    n.PrimaryLocationId, n.SecondaryLocationId, n.FbiNumber, n.LocalNumber, n.IsUnidentified, n.IsDeleted,
                    Dobs = n.AdditionalDatesOfBirth.Where(d => d.RemovedAtUtc == null).Select(d => new { d.DateOfBirth, d.SourceOwnerId }).ToList(),
                    Identifiers = n.Identifiers.Where(i => i.RemovedAtUtc == null).Select(i => i.Value).ToList(),
                    Addresses = n.Addresses.Where(a => a.RemovedAtUtc == null).Select(a => a.LocationId).ToList(),
                    Aliases = n.Aliases.Where(a => a.RemovedAtUtc == null).Select(a => new { a.LastOrBusinessName, a.FirstName, a.MiddleName }).ToList(),
                })
                .ToListAsync(cancellationToken);
            var closed = closedSources is null
                ? new HashSet<Guid>()
                : await closedSources(rows.SelectMany(n => n.Dobs).Select(d => d.SourceOwnerId).OfType<Guid>().Distinct().ToList());
            wanted.Clear();
            foreach (var n in rows)
            {
                facts[n.Id] = new NameFacts(
                    n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth,
                    n.Dobs.Where(d => d.SourceOwnerId is not { } source || !closed.Contains(source)).Select(d => d.DateOfBirth).ToList(), n.DriversLicenseNumber,
                    n.SocialSecurityNumber, n.Identifiers,
                    new[] { n.PrimaryPhone, n.WorkPhone, n.OtherPhone }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList(),
                    n.Addresses.Concat(new[] { n.PrimaryLocationId, n.SecondaryLocationId }.OfType<Guid>()).Distinct().ToList(),
                    n.Aliases.Select(a => (a.LastOrBusinessName, a.FirstName, a.MiddleName)).ToList())
                {
                    IsUnidentified = n.IsUnidentified,
                    IsDeleted = n.IsDeleted,
                    Numbers = NumbersOf([n.DriversLicenseNumber, n.SocialSecurityNumber, n.FbiNumber, n.LocalNumber, .. n.Identifiers]).ToList(),
                };
                if (n.MergedIntoNameId is { } survivor && survivor != n.Id)
                {
                    mergedInto[n.Id] = survivor;
                    if (!facts.ContainsKey(survivor))
                        wanted.Add(survivor);
                }
            }
        }

        var survivorOf = new Dictionary<Guid, Guid>();
        foreach (var id in facts.Keys)
        {
            var end = id;
            for (var hop = 0; hop < MaxMerges && mergedInto.TryGetValue(end, out var next); hop++)
                end = next;
            if (end != id)
                survivorOf[id] = end;
        }
        // The survivor answers for every name merged into it: every recorded name, date of birth, phone and address.
        var merged = facts.ToDictionary(f => f.Key, f => f.Value);
        foreach (var group in survivorOf.GroupBy(s => s.Value))
        {
            if (!facts.TryGetValue(group.Key, out var survivor))
                continue;
            var all = group.Select(g => facts[g.Key]).Prepend(survivor).ToList();
            merged[group.Key] = survivor with
            {
                OtherDatesOfBirth = all.SelectMany(f => f.OtherDatesOfBirth.Concat(f.DateOfBirth is { } d ? [d] : [])).Distinct().ToList(),
                Identifiers = all.SelectMany(f => f.Identifiers).Distinct().ToList(),
                Numbers = all.SelectMany(f => f.Numbers).Distinct().ToList(),
                Phones = all.SelectMany(f => f.Phones).Distinct().ToList(),
                AddressLocationIds = all.SelectMany(f => f.AddressLocationIds).Distinct().ToList(),
                Aliases = all.SelectMany(f => f.Aliases.Append((f.LastOrBusinessName, f.FirstName, f.MiddleName))).Distinct().ToList(),
            };
        }
        return (merged, survivorOf);
    }

    public static async Task<IReadOnlyDictionary<Guid, SnapshotFacts>> ArrestSnapshotsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> arrestIds, CancellationToken cancellationToken) =>
        arrestIds.Count == 0
            ? new Dictionary<Guid, SnapshotFacts>()
            : (await db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(access)
                .Where(s => arrestIds.Contains(s.ArrestId))
                .Select(s => new
                {
                    s.ArrestId, s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName, s.DateOfBirth, s.DriversLicenseNumber,
                    s.SocialSecurityNumber, s.PrimaryPhone, s.WorkPhone, s.OtherPhone,
                    s.PrimaryLocationAddress, s.SecondaryLocationAddress, s.PrimaryLocationId, s.SecondaryLocationId, s.SourceNameId,
                    s.FbiNumber, s.LocalNumber,
                })
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.ArrestId)
            .ToDictionary(g => g.Key, g => g.First() is var s
                ? new SnapshotFacts(s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName, s.DateOfBirth, s.DriversLicenseNumber,
                    s.SocialSecurityNumber, new[] { s.PrimaryPhone, s.WorkPhone, s.OtherPhone }.OfType<string>().ToList(),
                    new[] { s.PrimaryLocationAddress, s.SecondaryLocationAddress }.OfType<string>().Where(a => a.Length > 0).ToList(),
                    new[] { s.PrimaryLocationId, s.SecondaryLocationId }.OfType<Guid>().ToList())
                {
                    SourceNameId = s.SourceNameId,
                    Numbers = NumbersOf([s.DriversLicenseNumber, s.SocialSecurityNumber, s.FbiNumber, s.LocalNumber]).ToList(),
                }
                : null!);

    public static async Task<IReadOnlyDictionary<Guid, SnapshotFacts>> CitationSnapshotsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> citationIds, CancellationToken cancellationToken) =>
        citationIds.Count == 0
            ? new Dictionary<Guid, SnapshotFacts>()
            : (await db.CitationNameSnapshots.AsNoTracking().ReadToDecide(access)
                .Where(s => citationIds.Contains(s.CitationId))
                .Select(s => new
                {
                    s.CitationId, s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName, s.DateOfBirth, s.DriversLicenseNumber,
                    s.SocialSecurityNumber, s.PrimaryPhone, s.WorkPhone, s.OtherPhone,
                    s.PrimaryLocationAddress, s.SecondaryLocationAddress, s.PrimaryLocationId, s.SecondaryLocationId, s.SourceNameId,
                    s.FbiNumber, s.LocalNumber,
                })
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.CitationId)
            .ToDictionary(g => g.Key, g => g.First() is var s
                ? new SnapshotFacts(s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName, s.DateOfBirth, s.DriversLicenseNumber,
                    s.SocialSecurityNumber, new[] { s.PrimaryPhone, s.WorkPhone, s.OtherPhone }.OfType<string>().ToList(),
                    new[] { s.PrimaryLocationAddress, s.SecondaryLocationAddress }.OfType<string>().Where(a => a.Length > 0).ToList(),
                    new[] { s.PrimaryLocationId, s.SecondaryLocationId }.OfType<Guid>().ToList())
                {
                    SourceNameId = s.SourceNameId,
                    Numbers = NumbersOf([s.DriversLicenseNumber, s.SocialSecurityNumber, s.FbiNumber, s.LocalNumber]).ToList(),
                }
                : null!);

    /// <summary>
    /// The plates and VINs of every vehicle on the report, on its linked arrests and citations and on the field contacts linked to any of
    /// them, in normal form, read to decide: a vehicle or an item taken off one of the reports since included, because the text may still say
    /// its number (a record no longer linked, or a vehicle taken off a contact, leaves nothing to read). Each vehicle by every number it is
    /// recorded with, a plate it no longer has among them. Gov't Code 552.130 covers what relates to a vehicle's title or registration,
    /// whoever the vehicle belongs to; year, make, model and color describe it, and stay.
    /// </summary>
    public static async Task<IReadOnlySet<string>> VehicleNumbersAsync(
        IApplicationDbContext db, RecordAccess access, Guid incidentId, IReadOnlyList<Guid> arrestIds, IReadOnlyList<Guid> citationIds,
        CancellationToken cancellationToken)
    {
        if (access.AgencyId == Guid.Empty)
            throw new InvalidOperationException("Protections cannot be read without an active agency.");
        List<Guid> records = [incidentId, .. arrestIds, .. citationIds];
        string[] types = [InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation];
        var vehicles = new HashSet<Guid>();
        var numbers = new HashSet<string>(StringComparer.Ordinal);
        void Add(Guid? vehicleId, string? plate = null, string? vin = null)
        {
            if (vehicleId is { } id)
                vehicles.Add(id);
            if (VictimVehicles.SeenPlate(plate) is { } seen)
                numbers.Add(seen);
            if (VictimVehicles.SeenVin(vin) is { } normal)
                numbers.Add(normal);
        }

        foreach (var entry in await db.VehicleInvolvements.AsNoTracking().ReadToDecide(access)
                     .Where(i => types.Contains(i.OwnerType) && records.Contains(i.OwnerId))
                     .Select(i => new { i.VehicleId }).ToListAsync(cancellationToken))
            Add(entry.VehicleId);

        // A vehicle listed as property (stolen, recovered, evidence): the item names its record, or holds the VIN itself when it was entered
        // before items named one (1.9 D24). On a vehicle a serial number is a VIN.
        var listed = await db.PropertyInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(i => types.Contains(i.OwnerType) && records.Contains(i.OwnerId))
            .Select(i => new { i.PropertyItemId, Copied = i.Snapshot == null ? null : i.Snapshot.SerialNumber, Code = i.Snapshot == null ? null : i.Snapshot.PropertyDescriptionCode })
            .ToListAsync(cancellationToken);
        var itemIds = listed.Select(i => i.PropertyItemId).Distinct().ToList();
        var items = itemIds.Count == 0 ? [] : await db.PropertyItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(p => itemIds.Contains(p.Id))
            .Select(p => new { p.Id, p.VehicleId, p.SerialNumber, p.PropertyDescriptionCode })
            .ToListAsync(cancellationToken);
        static bool IsVehicle(string? code) => code is not null && NibrsCodes.MotorVehicleDescriptions.Contains(code);
        foreach (var item in items.Where(p => p.VehicleId is not null || IsVehicle(p.PropertyDescriptionCode)))
            Add(item.VehicleId, vin: item.SerialNumber);
        foreach (var entry in listed.Where(i => IsVehicle(i.Code)))
            Add(null, vin: entry.Copied);

        // A citation's vehicle is its own copy, with a plate and no VIN: the vehicle record it was linked to has both.
        if (citationIds.Count > 0)
        {
            foreach (var cited in await db.CitationVehicles.AsNoTracking()
                         .Where(v => citationIds.Contains(v.CitationId) && v.AgencyId == access.AgencyId && v.PlateNumber != null)
                         .Select(v => new { v.PlateNumber }).ToListAsync(cancellationToken))
                Add(null, cited.PlateNumber);
            foreach (var link in await db.CitationVehicleLinks.AsNoTracking()
                         .Where(l => citationIds.Contains(l.CitationId) && l.VehicleId != null)
                         .Select(l => new { l.VehicleId }).ToListAsync(cancellationToken))
                Add(link.VehicleId);
        }

        // The stop that led to the report: a contact's vehicle may be known by its plate alone.
        foreach (var seen in await db.FieldContacts.AsNoTracking().ReadToDecide(access)
                     .Where(c => c.Links.Any(l => types.Contains(l.RecordType) && records.Contains(l.RecordId)))
                     .SelectMany(c => c.Vehicles)
                     .Select(v => new { v.VehicleId, v.PlateNumber, Vin = v.Snapshot == null ? null : v.Snapshot.Vin })
                     .ToListAsync(cancellationToken))
            Add(seen.VehicleId, seen.PlateNumber, seen.Vin);

        var (plates, vins) = await VictimVehicles.PlatesAndVinsOfAsync(db, [.. vehicles], shownTo: access.AgencyId, cancellationToken);
        numbers.UnionWith(plates);
        numbers.UnionWith(vins);
        return numbers;
    }

    /// <summary>
    /// How each location is written, for finding it in text and comparing it with another: its street line, or an intersection's
    /// streets, its coordinates, and the names or description of a place that is known by those (roadmap 1.12). A location can have
    /// several.
    /// </summary>
    public static async Task<IReadOnlyList<(Guid Id, string StreetLine)>> StreetLinesAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> locationIds, CancellationToken cancellationToken)
    {
        if (locationIds.Count == 0)
            return [];
        var rows = await db.Locations.AsNoTracking().ReadToDecide(access)
            .Where(l => locationIds.Contains(l.Id))
            .Select(l => new
            {
                l.Id, l.JurisdictionId, l.Kind, l.StreetNumber, l.PreDirectionId, l.StreetAddress, l.StreetTypeId, l.PostDirectionId, l.CrossStreetName,
                l.Address, l.City, l.CommonPlaceName, l.PlaceDescription, l.Latitude, l.Longitude, l.LegacyCoordinatesText,
                OtherNames = l.PlaceNames.Where(n => n.SortOrder > 0).Select(n => n.Name).ToList(),
            })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
            return [];
        var labelOf = await LocationAddressFormatter.LabelsAsync(
            db, rows[0].JurisdictionId, rows.SelectMany(l => new[] { l.PreDirectionId, l.StreetTypeId, l.PostDirectionId }), cancellationToken);
        return rows.SelectMany(l =>
            {
                var street = LocationAddressFormatter.Intersection(
                    string.Join(' ', new[] { l.StreetNumber, l.StreetAddress }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim())),
                    l.CrossStreetName);
                // With the direction and the street type its picklists give, as a print writes it: "100 N Larkspur Ln".
                var written = LocationAddressFormatter.StreetLine(
                    l.StreetNumber, labelOf(l.PreDirectionId), l.StreetAddress, labelOf(l.StreetTypeId), labelOf(l.PostDirectionId));
                // Its point, or the text recorded before the numbers, which can be one that nobody has read yet.
                string?[] point = [GeoCoordinates.Text(l.Latitude, l.Longitude), l.LegacyCoordinatesText];
                IEnumerable<string?> lines = l.Kind switch
                {
                    LocationKinds.Address => [street, written, .. point.Where(IsPoint)],
                    // Its one-line address, which the server writes, has the street types that the names alone lack.
                    LocationKinds.Intersection => [street, l.Address?.Split(',')[0], .. point.Where(IsPoint)],
                    LocationKinds.NamedPlace => [street, written, l.CommonPlaceName, .. l.OtherNames, .. OneLine(l.Address, l.City), .. point.Where(IsPoint)],
                    LocationKinds.DescribedPlace =>
                        [street, written, LocationAddressFormatter.PlaceText(l.Kind, null, l.PlaceDescription, null), .. OneLine(l.Address, l.City), .. point.Where(IsPoint)],
                    _ => [.. point, .. OneLine(l.Address, l.City)],
                };
                // "Trailer" finds nothing alone, and would be withheld wherever a text says it.
                return lines.Where(line => !string.IsNullOrWhiteSpace(line))
                    .Select(line => AddressLines.TellsAPlace(line!) ? line!.Trim() : $"{line!.Trim()}, {l.City}".TrimEnd(',', ' '))
                    .Where(line => AddressLines.TellsAPlace(line)).Distinct().Select(line => (l.Id, line));
            })
            .ToList();

        static bool IsPoint(string? text) => GeoCoordinates.TryRead(text, out _, out _);

        // The street of a place whose record gives it only in its one-line address; its city alone says nothing.
        static IEnumerable<string> OneLine(string? address, string city) => AddressLines.Of(address).Where(line =>
            city.Trim().Length == 0 ? AddressLines.IsStreet(line) : !string.Equals(line, city.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
