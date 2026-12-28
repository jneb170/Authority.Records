using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Charges.Queries.GetChargesByArrest;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Affidavits;

/// <summary>
/// What one affidavit says now (post-MVP item 12, PR 2): the filled parts read again from the arrest, the statement, the close, and
/// what is still missing. A print draws it; marking a print as signed builds it again and compares the fingerprints.
/// </summary>
/// <param name="Form">One of <see cref="AffidavitForms"/>: the closing words it has.</param>
/// <param name="IsDraft">No statement or no affiant: it prints "DRAFT" on every page, keeps no file and can't be marked as sworn.</param>
/// <param name="Missing">What the writer is told before printing; a warning, never a refusal.</param>
/// <param name="Fingerprints">Of the form with every word of <paramref name="Sections"/>, and of the parts that can hold a protected name.</param>
/// <param name="IncidentId">The incident whose number, offense date and place it gives; null where the arrest has none.</param>
internal sealed record AffidavitDocument(
    ArrestDto Arrest,
    string Title,
    string RecordLabel,
    string Form,
    bool IsDraft,
    IReadOnlyList<string> Missing,
    Guid? AffiantUserId,
    string? AffiantName,
    string? AffiantBadge,
    IReadOnlyList<ReportSection> Sections,
    AffidavitFingerprints Fingerprints,
    Guid? IncidentId);

/// <summary>
/// Reads an affidavit's parts as the arrest's print reads them (<see cref="ArrestReportBuilder"/>) and lays them out. It reads the
/// same for everybody who may print it: a part the caller may not read is a refusal, never a hole, the names the arrest's incidents
/// protect are replaced (<see cref="Protections"/>), and a place says nothing of anybody protected on another report.
/// </summary>
internal sealed class AffidavitDocumentBuilder(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IUserLookupService users,
    ICaseAssigneeDirectory directory, ReportPrinter p)
{
    public const string ProtectedAccusedCode = ArrestAffidavit.CodePrefix + "protected-accused";

    /// <summary>
    /// Said where the arrest has an incident, or names a place, that the caller may not open. It does not say which: the arrest's own read
    /// keeps from such a caller that there is an incident.
    /// </summary>
    public const string NotOpenMessage =
        "An affidavit is printed whole or not at all, and you may not open a part of this one. Ask somebody who may open all of it to print it.";

    /// <summary>What printing needs beside writing: each part of the affidavit is one of these to read.</summary>
    private static readonly (string Permission, string What)[] Needs =
    [
        (Permissions.RecordsPrint, "print records"),
        (Permissions.ArrestRead, "read arrests"),
        (Permissions.NameRead, "read names"),
        (Permissions.ChargeRead, "read charges"),
    ];

    /// <summary>True when the caller holds every permission a print needs whatever the arrest holds.</summary>
    public static bool MayPrint(ICurrentUserContext user) => Needs.All(n => user.HasPermission(n.Permission));

    public async Task<AffidavitDocument> BuildAsync(ArrestAffidavit affidavit, CancellationToken cancellationToken)
    {
        foreach (var (permission, what) in Needs)
            Require(permission, what);

        var arrest = await sender.Send(new GetArrestByIdQuery(affidavit.ArrestId) { AsRecorded = true }, cancellationToken)
            ?? throw new InvalidOperationException("Arrest record not found.");
        // Whether the caller may read the statement is asked of its own read. What it says is read from the row: the read's copy is written after
        // a save, and what is printed and compared must be the text that marking it as sworn locks.
        if (!(await sender.Send(
                new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, arrest.Id) { AsRecorded = true, Affidavits = true }, cancellationToken))
            .Any(n => n.Id == affidavit.NarrativeId))
            throw new InvalidOperationException(AffidavitAccess.NotFound);
        var written = await db.Narratives.AsNoTracking().Where(n => n.Id == affidavit.NarrativeId).Select(n => n.Content).FirstAsync(cancellationToken);

        await p.LoadAsync(cancellationToken);
        var rules = p.State.Affidavit;
        var missing = new List<string>();

        // The names the arrest's incidents protect are replaced, as on every print of the arrest.
        var protections = await ProtectionsAsync(arrest.Id, cancellationToken);
        var pseudonyms = protections.All;
        var person = arrest.AtTimeOfName;
        var recordedName = ReportPrinter.PersonName(person, arrest.SuspectName);
        var protectedAccused = pseudonyms.VictimOf(arrest.NameId, recordedName, person?.DateOfBirth);

        // ---- The accused, as at the arrest. No SSN and no licence number. ----
        var label = await ReportParts.LabelsAsync(db, tenant, [person?.SexId, person?.RaceId], cancellationToken);
        // Code of Criminal Procedure art. 15.05: the accused's name or, where it is not known, "some reasonably definite description".
        var nameUnknown = (string.IsNullOrWhiteSpace(person?.LastOrBusinessName) && string.IsNullOrWhiteSpace(arrest.SuspectName))
            || (arrest.NameId is { } nameId
                && await db.Names.AsNoTracking().AnyAsync(n => n.Id == nameId && n.IsUnidentified, cancellationToken));
        if (nameUnknown)
            missing.Add("The accused's name is not known: describe them in the statement, as definitely as you can.");
        var accused = new ReportFields(
        [
            new("Name", recordedName),
            new("Date of birth", ReportPrinter.Date(person?.DateOfBirth)),
            new("Sex", label(person?.SexId)),
            new("Race", label(person?.RaceId)),
            new("Height", person?.HeightInches is { } h ? $"{h / 12}' {h % 12}\"" : null),
            new("Weight", person?.WeightLbs is { } w ? $"{w} lb" : null),
        ]);

        // ---- The charges the writer ticked, as the arrest has them now. ----
        var ticked = affidavit.ChargeLines.ToHashSet();
        var charges = (await sender.Send(new GetChargesByArrestQuery(arrest.Id), cancellationToken))
            .Where(c => c.ArrestLine is { } line && ticked.Contains(line.LineId)).ToList();
        if (charges.Count == 0)
            missing.Add("A charge: tick at least one of the arrest's charges.");
        if (charges.Count < ticked.Count)
            missing.Add("A charge that was ticked is no longer on the arrest: check which charges are ticked.");
        var dated = charges.Any(c => c.ArrestLine?.OffenseDate is not null);
        IReadOnlyList<string> headers = ["Offense", "Statute", "Level", "Counts", .. dated ? ["Offense date"] : Array.Empty<string>()];
        var chargeTable = new ReportTable(headers, charges.Select(c => (IReadOnlyList<string?>)
        [
            c.ArrestLine?.FamilyViolence is true ? $"{c.OffenseName} (family violence)" : c.OffenseName, c.StatuteLabel, c.LevelLabel,
            (c.ArrestLine?.Counts ?? 1).ToString(CultureInfo.InvariantCulture),
            .. dated ? [c.ArrestLine?.OffenseDate is { } on ? on.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) : ""] : Array.Empty<string?>(),
        ]).ToList(), "No charge chosen.");

        // ---- The offense's date and place, from the arrest's primary incident: never the arrest's in their place. ----
        string? offenseOn = null, offensePlace = null, offenseCounty = null, incidentNumber = null;
        // The arrest's read says nothing of an incident the caller may not open, so whether there is one is asked of the row itself: an
        // affidavit that says there is none because its printer could not see it would be sworn to without the offense's date and place.
        // One that was deleted gives nothing to anybody, so it counts as none; the line says the same for both, so it does not tell which.
        var storedIncidentId = await db.Arrests.AsNoTracking().Where(a => a.Id == arrest.Id).Select(a => a.PrimaryIncidentId).FirstOrDefaultAsync(cancellationToken);
        var isDeleted = storedIncidentId is { } stored
            && await db.Incidents.AsNoTracking().ReadToDecide(db.Access).AnyAsync(i => i.Id == stored && i.IsDeleted, cancellationToken);
        var primaryIncidentId = isDeleted ? null : arrest.PrimaryIncidentId;
        if (storedIncidentId is not null && !isDeleted && primaryIncidentId is null)
            throw new UnauthorizedAccessException(NotOpenMessage);
        if (primaryIncidentId is not { } incidentId)
        {
            missing.Add("The date and place of the offense: the arrest has no incident on file.");
        }
        else
        {
            var incident = await sender.Send(new GetIncidentByIdQuery(incidentId) { AsRecorded = true }, cancellationToken)
                ?? throw new UnauthorizedAccessException(NotOpenMessage);
            incidentNumber = arrest.PrimaryIncidentNum;
            if (incident.OccurredOn is null)
                missing.Add("The date of the offense: the incident does not say when it occurred.");
            else
                offenseOn = p.OccurredSpan(incident);
            if (incident.LocationId is null)
                missing.Add("The place of the offense: the incident has no location.");
            else
            {
                (offensePlace, offenseCounty) = await PlaceAsync(incident.LocationId, incidentId, protections, cancellationToken);
                if (offensePlace is null)
                    missing.Add("The place of the offense: the incident's location is no longer on file.");
            }
        }
        var (arrestPlace, _) = await PlaceAsync(arrest.LocationId, primaryIncidentId, protections, cancellationToken);
        // Said only to one who may read every part, and as the arrest's print says it: that a pseudonym is why, only to one who may open the
        // incident that has it.
        if (protectedAccused is not null)
            throw new DomainException(ProtectedAccusedCode, protectedAccused.ShowsPseudonym
                ? "The arrested person is a victim whose name a pseudonym protects on a linked incident, and an affidavit must name the accused. It can't be printed or marked here."
                : "A print of this arrest withholds the arrested person's name, and an affidavit must name the accused. It can't be printed or marked here.");
        var text = protections.Text(written)?.Trim() ?? "";
        if (protections.NeedAnIncidentThatIsClosed)
            throw new UnauthorizedAccessException(NotOpenMessage);

        // ---- The affiant: another officer of the agency who writes it, else the arresting officer the arrest names. ----
        Guid? affiantUserId;
        string? affiantName, affiantBadge;
        if (affidavit.AffiantUserId is { } writer)
        {
            affiantUserId = writer;
            affiantName = await users.GetDisplayNameAsync(writer, cancellationToken);
            affiantBadge = await db.Personnel.AsNoTracking().Where(x => x.AgencyId == arrest.AgencyId && x.UserId == writer)
                .Select(x => x.BadgeNumber).FirstOrDefaultAsync(cancellationToken);
        }
        else
        {
            var officer = arrest.Officers.FirstOrDefault(o => o.Role == OfficerOfRecordRoles.Arresting);
            affiantUserId = officer?.UserId;
            affiantName = officer?.Name;
            affiantBadge = officer?.BadgeNumber;
        }
        affiantName = string.IsNullOrWhiteSpace(affiantName) ? null : affiantName.Trim();
        affiantBadge = string.IsNullOrWhiteSpace(affiantBadge) ? null : affiantBadge.Trim();
        if (affiantName is null)
            missing.Add("An affiant: the arrest names no arresting officer. Name one on the arrest, or make yourself the affiant.");
        else if (affiantName.Contains('@', StringComparison.Ordinal))
            missing.Add("The affiant's full name: the account has none, so the affidavit would show an email address.");
        var affiant = affiantName is null ? null : affiantBadge is null ? affiantName : $"{affiantName}, badge {affiantBadge}";

        if (text.Length == 0)
            missing.Add("The statement: nothing is written yet.");
        if (charges.Any(c => rules.AsksProtectiveOrderInformation(c.StatuteCode, c.StatuteCitation, c.ArrestLine?.FamilyViolence)))
            missing.Add(rules.ProtectiveOrderReminder!);

        var replaces = affidavit.ReplacesAffidavitId is not { } replacedId ? null
            : await db.ArrestAffidavits.AsNoTracking().Where(a => a.Id == replacedId).Select(a => new { a.Number, a.SwornAtUtc, a.SwornForm }).FirstOrDefaultAsync(cancellationToken);
        var number = string.IsNullOrWhiteSpace(arrest.ArrestNum) ? $"#{arrest.RecordNumber}" : arrest.ArrestNum;
        var settings = await AgencySettings.ReadAsync(db, arrest.AgencyId, cancellationToken);
        var form = AffidavitFormChoice.For(settings.Effective(ConfigurationKeys.AffidavitForm), affidavit.Form);

        var sections = new List<ReportSection>
        {
            new("accused", "The accused", [accused]),
            new("offense", "Offense", [
                chargeTable,
                new ReportFields([
                    new("Date of offense", offenseOn ?? "Not recorded"),
                    new("Place of offense", offensePlace ?? "Not recorded"),
                    new("County", offenseCounty),
                    new("Incident", incidentNumber),
                ]),
            ]),
            new("arrest", "Arrest", [
                new ReportFields([
                    new("Arrest number", number),
                    new("Arrested", p.WallClock(arrest.ArrestedAt, arrest.ArrestedAtZone, arrest.ArrestedAtTimeUnknown)),
                    new("Place of arrest", arrestPlace ?? "Not recorded"),
                    new("Affiant", affiant ?? "Not named"),
                    .. replaces is null ? [] : new ReportField[]
                    {
                        new("Replaces", $"Affidavit {replaces.Number}{(replaces.SwornAtUtc is { } at ? $", {AffidavitLines.SwornWord(replaces.SwornForm)} {p.Time(at)}" : "")}"),
                    },
                ]),
            ]),
            new("statement", "Statement", [
                new ReportSigning([new ReportSigningPart(rules.StatementHeading)]),
                new ReportText("", null, text.Length == 0 ? "No statement is written yet." : text),
            ]),
            new("signing", form == AffidavitForms.Declaration ? "Declaration" : "Oath",
                [Signing(rules, form, settings.Effective(ConfigurationKeys.AffidavitAddedLine), affiantName, affiant,
                    await directory.GetAgencyNameAsync(arrest.AgencyId, cancellationToken) ?? p.Settings.HeaderText)]),
        };
        if (protections.PrintAPseudonym)
            sections[0] = sections[0] with { Blocks = [await p.PseudonymNoteAsync(cancellationToken), .. sections[0].Blocks] };

        return new AffidavitDocument(
            arrest, rules.Title, $"Arrest {number}", form, IsDraft: text.Length == 0 || affiantName is null, missing,
            affiantUserId, affiantName, affiantBadge, sections,
            new AffidavitFingerprints(
                ArrestAffidavitFile.FingerprintOf(form, [rules.Title, affiantUserId?.ToString(), .. Words(sections)]),
                ArrestAffidavitFile.FingerprintOf("statement", [recordedName, text]),
                ArrestAffidavitFile.FingerprintOf("places", [offensePlace, arrestPlace])),
            primaryIncidentId);
    }

    private async Task<Protections> ProtectionsAsync(Guid arrestId, CancellationToken cancellationToken)
    {
        // In one order whoever asks: where one person has two pseudonyms, the first incident's stands.
        var incidentIds = (await PrintPseudonyms.IncidentsOfArrestsAsync(db, [arrestId], cancellationToken))[arrestId].Distinct().Order().ToList();
        var loaded = await PrintPseudonyms.LoadAsync(db, incidentIds.Select(i => (Guid?)i), cancellationToken);
        if (loaded.IsEmpty)
            return new(PseudonymSubstitution.Nothing, []);
        // A deleted incident is open to nobody, so nobody could print where one counted as closed. Its victims' names are withheld from everybody.
        var deleted = await db.Incidents.AsNoTracking().ReadToDecide(db.Access)
            .Where(i => incidentIds.Contains(i.Id) && i.IsDeleted).Select(i => i.Id).ToListAsync(cancellationToken);
        return new(loaded.For(incidentIds.Select(i => (Guid?)i)), [.. incidentIds.Except(deleted).Select(i => loaded.For(i))]);
    }

    /// <summary>
    /// What the arrest's incidents protect, as an affidavit prints it. A pseudonym is shown only to who may open the incident it is recorded on
    /// (D26), so any other print of an arrest reads by who prints it. An affidavit is kept, compared with later and sworn to, and must not: where a
    /// protection of an incident that is closed to the caller bears on what is printed, they do not print it, and where none does, neither the
    /// words nor the note depend on it.
    /// </summary>
    /// <param name="all">The substitution that every print of the arrest makes.</param>
    /// <param name="byIncident">The same of each incident that is not deleted.</param>
    private sealed class Protections(PseudonymSubstitution all, IReadOnlyList<PseudonymSubstitution> byIncident)
    {
        public PseudonymSubstitution All => all;

        /// <summary>Something printed was replaced for an incident the caller may not open, or has a pseudonym that is recorded there.</summary>
        public bool NeedAnIncidentThatIsClosed { get; private set; }

        /// <summary>Something printed was replaced for an incident, or has a pseudonym that is recorded there, so the print carries the note.</summary>
        public bool PrintAPseudonym { get; private set; }

        public string? Text(string? recorded) => Printed(recorded, s => s.Text(recorded));

        public string? Place(Guid locationId, PrintedPlace recorded) => Printed(recorded.Text, s => s.PlaceCell(locationId, recorded));

        private string? Printed(string? recorded, Func<PseudonymSubstitution, string?> replaced)
        {
            foreach (var incident in byIncident)
                if (replaced(incident) != recorded || incident.Victims.Any(v => HasPseudonym(recorded, v.Pseudonym)))
                {
                    PrintAPseudonym = true;
                    NeedAnIncidentThatIsClosed |= !incident.ShowsPseudonym;
                }
            return replaced(all);
        }

        /// <summary>The writer typed the pseudonym in place of the name, as they should.</summary>
        private static bool HasPseudonym(string? text, string pseudonym)
        {
            for (var at = text?.IndexOf(pseudonym, StringComparison.OrdinalIgnoreCase) ?? -1; at >= 0;
                 at = text!.IndexOf(pseudonym, at + 1, StringComparison.OrdinalIgnoreCase))
                if ((at == 0 || !char.IsLetterOrDigit(text![at - 1]))
                    && (at + pseudonym.Length >= text!.Length || !char.IsLetterOrDigit(text[at + pseudonym.Length])))
                    return true;
            return false;
        }
    }

    /// <summary>
    /// The close: every line is blank, to sign and to write on by hand. The agency's added line stands above the first signature, so
    /// the affiant swears to it with the rest.
    /// </summary>
    private static ReportSigning Signing(AffidavitRules rules, string form, string? addedLine, string? affiantName, string? affiant, string agencyName) =>
        new(
        [
            .. string.IsNullOrWhiteSpace(addedLine) ? [] : new ReportSigningPart[] { new(addedLine.Trim()) },
            .. form == AffidavitForms.Declaration
                ? new ReportSigningPart[]
                {
                    new(rules.DeclarationText(affiantName ?? "____________________", OneLine(agencyName))),
                    new(AffidavitRules.DeclarationExecutedLine),
                    new(null, affiant is null ? AffidavitRules.DeclarantLabel : $"{AffidavitRules.DeclarantLabel}: {affiant}"),
                }
                :
                [
                    new(null, affiant is null ? AffidavitRules.AffiantSignatureLabel : $"{AffidavitRules.AffiantSignatureLabel}: {affiant}"),
                    new(rules.OathLine, "Date"),
                    new(null, AffidavitRules.OathGiverSignatureLabel),
                    new(null, AffidavitRules.OathGiverNameLabel),
                ],
        ]);

    private static string OneLine(string text) => string.Join(", ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>
    /// A place as the affidavit prints it. The kept file must read the same whoever opens it, so after the names the arrest's own
    /// incidents protect are replaced, the name a place has for anybody protected on another report is left out for every printer,
    /// as a filing packet does (<see cref="Release.Pseudonyms.ScreenPseudonyms.ForFilingAsync"/>), and not only for a printer whose
    /// screens hide it (<see cref="ReportPrinter.PlaceCellAsync"/>).
    /// </summary>
    /// <returns>None where the location was deleted, which closes a print to nobody. Else the place, and its county where nothing of the place was left out (art. 15.05: the place "as definitely as can be done").</returns>
    private async Task<(string? Text, string? County)> PlaceAsync(Guid? locationId, Guid? incidentId, Protections protections, CancellationToken cancellationToken)
    {
        if (locationId is not { } id)
            return (null, null);
        Require(Permissions.LocationRead, "read locations");
        var place = await sender.Send(new Locations.Queries.GetLocationById.GetLocationByIdQuery(id) { AsRecorded = true }, cancellationToken);
        var stored = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (stored is null)
            return (null, null);
        if (place is null)
            throw new UnauthorizedAccessException(NotOpenMessage);
        var recorded = PrintedPlace.Of(place);
        var cell = protections.Place(id, recorded);
        var words = await Release.Pseudonyms.ScreenPseudonyms.ForFilingAsync(db, incidentId ?? Guid.Empty, [stored], cancellationToken);
        return cell == recorded.Text
            ? (protections.All.PlaceCell(id, PrintedPlace.Of(Locations.LocationAddressFormatter.Shown(place, words))), Blank(place.County))
            : (words.Address(id, cell), null);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private void Require(string permission, string what)
    {
        if (!currentUser.HasPermission(permission))
            throw new UnauthorizedAccessException(
                $"An affidavit is printed whole or not at all: printing or marking it needs permission to {what}.");
    }

    /// <summary>Every word the sections print, in order, for the fingerprint.</summary>
    private static IEnumerable<string?> Words(IEnumerable<ReportSection> sections)
    {
        foreach (var section in sections)
        {
            yield return section.Title;
            foreach (var block in section.Blocks)
            {
                switch (block)
                {
                    case ReportFields fields:
                        foreach (var field in fields.Fields)
                        {
                            yield return field.Label;
                            yield return field.Value;
                        }
                        break;
                    case ReportTable table:
                        foreach (var header in table.Headers)
                            yield return header;
                        foreach (var cell in table.Rows.SelectMany(r => r))
                            yield return cell;
                        break;
                    case ReportText body:
                        yield return body.Heading;
                        yield return body.Body;
                        break;
                    case ReportNote note:
                        yield return note.Text;
                        break;
                    case ReportSigning signing:
                        foreach (var part in signing.Parts)
                        {
                            yield return part.Text;
                            yield return part.Line;
                        }
                        break;
                }
            }
        }
    }
}
