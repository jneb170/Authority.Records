using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Charges.Queries.GetChargesByArrest;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Narratives;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Affidavits;

/// <summary>What the affidavit's requests share: finding the arrest and the affidavit, and the checks before a change.</summary>
internal static class AffidavitAccess
{
    public const string NotFound = "Affidavit not found.";

    /// <summary>The arrest as the caller may see it, or not found.</summary>
    public static async Task<Arrest> ArrestAsync(IApplicationDbContext db, Guid arrestId, CancellationToken cancellationToken) =>
        await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access).FirstOrDefaultAsync(a => a.Id == arrestId, cancellationToken)
        ?? throw new InvalidOperationException("Arrest record not found.");

    /// <summary>
    /// Before an affidavit of the arrest is started, changed, printed or marked: the caller sees the arrest and may edit arrests at a
    /// scope that covers it, and it is not closed, archived, void or deleted. Its review does not matter.
    /// </summary>
    public static async Task<Arrest> WritableArrestAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid arrestId, CancellationToken cancellationToken)
    {
        var arrest = await ArrestAsync(db, arrestId, cancellationToken);
        await IncidentNarrativeGuard.EnsureMayWriteArrestAsync(db, currentUser, arrestId, cancellationToken);
        return arrest;
    }

    /// <summary>The affidavit of this arrest, tracked, whose statement is not deleted; else not found.</summary>
    public static async Task<ArrestAffidavit> FindAsync(IApplicationDbContext db, Guid arrestId, Guid affidavitId, CancellationToken cancellationToken)
    {
        var affidavit = await db.ArrestAffidavits.FirstOrDefaultAsync(a => a.Id == affidavitId && a.ArrestId == arrestId, cancellationToken);
        if (affidavit is null || !await db.Narratives.AsNoTracking().AnyAsync(n => n.Id == affidavit.NarrativeId, cancellationToken))
            throw new InvalidOperationException(NotFound);
        return affidavit;
    }

    /// <summary>None is started, printed or marked on a juvenile's arrest: a birth date can be entered after one was started.</summary>
    public static async Task EnsureNotJuvenileAsync(IApplicationDbContext db, AgencySettings settings, Arrest arrest, CancellationToken cancellationToken)
    {
        if (await JuvenileCustody.IsAsync(db, settings, arrest, cancellationToken))
            throw new DomainException(ArrestAffidavit.CodePrefix + "juvenile", settings.State.Affidavit.JuvenileNote);
    }

    /// <summary>
    /// None is started, printed or marked on an arrest that a court sealed (roadmap 1.20; 3.3 B9): an affidavit is read outside the agency, and marked it would tell
    /// its reader of the seal. Asked of its custodian of records alone, since to anybody else there is no such arrest. The print that was signed
    /// before stays, and is opened as the arrest is.
    /// </summary>
    public static Task EnsureNotSealedAsync(IApplicationDbContext db, Arrest arrest, CancellationToken cancellationToken) =>
        SealedMarking.RefuseOutwardAsync(db, [arrest.Id], cancellationToken);

    /// <summary>
    /// The same of a sealed incident whose number, and whose offense's date and place, <paramref name="document"/> gives. Refused as a part that is closed to
    /// the caller is, with no code of its own: the arrest is not sealed, and its row in the audit log would tell of a seal to whoever reads it.
    /// </summary>
    public static async Task EnsureNoSealedPartAsync(IApplicationDbContext db, AffidavitDocument document, CancellationToken cancellationToken)
    {
        if (await HasSealedPartAsync(db, document, cancellationToken))
            throw new UnauthorizedAccessException(SealedMarking.OutwardMessage);
    }

    /// <summary>True only for the custodian of records: the document is built for nobody else to whom the incident is closed.</summary>
    public static async Task<bool> HasSealedPartAsync(IApplicationDbContext db, AffidavitDocument document, CancellationToken cancellationToken) =>
        document.IncidentId is { } incidentId && (await SealedMarking.SealedAmongAsync(db, [incidentId], cancellationToken)).Count > 0;

    /// <summary>The caller as the affiant, or null where they are the arrest's arresting officer, who is the affiant without being chosen.</summary>
    public static async Task<Guid?> WriterAsAffiantAsync(IApplicationDbContext db, Guid arrestId, Guid caller, CancellationToken cancellationToken) =>
        (await OfficersOfRecordReader.ForArrestsAsync(db, [arrestId], cancellationToken)).GetValueOrDefault(arrestId, [])
            .FirstOrDefault(o => o.Role == OfficerOfRecordRoles.Arresting)?.UserId == caller ? null : caller;

    /// <summary>What was typed of the signing, read in the arrest's zone; a time that was not retyped keeps its instant.</summary>
    public static async Task<AffidavitMarking> MarkingAsync(
        IApplicationDbContext db, IUserLookupService users, ILocalTimeEntryPolicyProvider? entryPolicies, Arrest arrest, DateTime? was,
        CustodyTime typed, string? entryTimeZoneId, Guid? oathGiverUserId, string? oathGiverName, string? oathGiverTitle, string? county,
        CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, arrest.AgencyId, cancellationToken);
        var zone = EntryTimeZone.Resolve(entryTimeZoneId, () => null) ?? CustodyTimes.ZoneOf(arrest, settings);
        var swornAt = was is { } kept && typed.Choice is null && AgencyLocalTime.FromUtc(kept, zone).Local == typed.At
            ? kept
            : EnteredRecordTime.Read(typed.At, zone, typed.Choice, entryPolicies, arrest.AgencyId, nameof(MarkArrestAffidavitSwornCommand.SwornAt))?.Utc
              ?? DateTime.SpecifyKind(typed.At, DateTimeKind.Utc);

        // Somebody of the agency chosen from its people is named as the agency names them, not as typed.
        if (oathGiverUserId is { } giver)
        {
            if (!await db.Personnel.AsNoTracking().AnyAsync(x => x.AgencyId == arrest.AgencyId && x.UserId == giver, cancellationToken))
                throw new DomainException(ArrestAffidavit.CodePrefix + "oath-giver.person", "That person is not one of this agency's people. Type the name instead.");
            oathGiverName = await users.GetDisplayNameAsync(giver, cancellationToken) ?? oathGiverName;
        }
        return new AffidavitMarking(swornAt, oathGiverUserId, oathGiverName, oathGiverTitle, county);
    }
}

public sealed class GetArrestAffidavitsHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<GetArrestAffidavitsQuery, ArrestAffidavitsDto?>
{
    public async Task<ArrestAffidavitsDto?> Handle(GetArrestAffidavitsQuery request, CancellationToken cancellationToken)
    {
        var arrest = await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access).FirstOrDefaultAsync(a => a.Id == request.ArrestId, cancellationToken);
        if (arrest is null)
            return null;

        var settings = await AgencySettings.ReadAsync(db, arrest.AgencyId, cancellationToken);
        var rules = settings.State.Affidavit;
        var setting = settings.Effective(ConfigurationKeys.AffidavitForm);
        var zone = CustodyTimes.ZoneOf(arrest, settings);
        CustodyTimeDto Time(DateTime utc) => CustodyTimes.Dto(utc, zone)!;

        // The statements as the caller may see them, with their locks: an affidavit whose statement was deleted is not listed.
        var statements = (await sender.Send(
                new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, arrest.Id) { Affidavits = true }, cancellationToken))
            .ToDictionary(n => n.Id);
        var rows = (await db.ArrestAffidavits.AsNoTracking().Where(a => a.ArrestId == arrest.Id).OrderBy(a => a.Number).ToListAsync(cancellationToken))
            .Where(a => statements.ContainsKey(a.NarrativeId)).ToList();
        var files = rows.Count == 0 ? [] : await db.ArrestAffidavitFiles.AsNoTracking().Where(f => f.ArrestId == arrest.Id)
            .Select(f => new { f.Id, f.AffidavitId, f.OutputNumber, f.Fingerprint, f.Form, f.CreatedAtUtc, f.PrintedByUserId, f.IncidentId })
            .ToListAsync(cancellationToken);

        var mayPrint = AffidavitDocumentBuilder.MayPrint(currentUser);
        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        var builder = new AffidavitDocumentBuilder(sender, db, tenant, currentUser, users, directory, printer);
        var people = await users.GetDisplayNamesAsync(
            rows.SelectMany(a => new[] { a.AffiantUserId, a.MarkedSwornByUserId, a.CorrectedByUserId }).OfType<Guid>()
                .Concat(files.Select(f => f.PrintedByUserId)).Distinct().ToList(), cancellationToken);
        string Person(Guid? id) => id is { } key ? people.GetValueOrDefault(key, "Unknown user") : "Unknown user";

        var officers = await OfficersOfRecordReader.ForArrestsAsync(db, [arrest.Id], cancellationToken);
        var arresting = officers.GetValueOrDefault(arrest.Id, []).FirstOrDefault(o => o.Role == OfficerOfRecordRoles.Arresting);
        var badges = await db.Personnel.AsNoTracking()
            .Where(x => x.AgencyId == arrest.AgencyId && rows.Select(a => a.AffiantUserId).Contains(x.UserId) && x.BadgeNumber != null)
            .ToDictionaryAsync(x => x.UserId, x => x.BadgeNumber, cancellationToken);
        static string? Named(string? name, string? badge) =>
            string.IsNullOrWhiteSpace(name) ? null : string.IsNullOrWhiteSpace(badge) ? name.Trim() : $"{name.Trim()}, badge {badge.Trim()}";

        // What GetArrestAffidavitFileQuery asks before it opens a print, but for a name protected on a report that the reader may not open, or since it was made.
        var open = await OpenIncidentsAsync(db, currentUser, [.. files.Select(f => f.IncidentId).Append(arrest.PrimaryIncidentId).OfType<Guid>()], cancellationToken);
        var opensPrints = mayPrint && (arrest.LocationId is null && arrest.PrimaryIncidentId is null || currentUser.HasPermission(Permissions.LocationRead))
            && (arrest.PrimaryIncidentId is not { } primary || open.Contains(primary)
                // A deleted one is none to the print of today.
                || await db.Incidents.AsNoTracking().ReadToDecide(db.Access).AnyAsync(i => i.Id == primary && i.IsDeleted, cancellationToken));

        // A charge line that was taken off the arrest is ticked nowhere, so the next save is sent without it.
        var ofArrest = await db.ArrestChargeLinks.AsNoTracking().Where(l => l.ArrestId == arrest.Id).Select(l => l.Id).ToHashSetAsync(cancellationToken);
        var juvenile = await JuvenileCustody.IsAsync(db, settings, arrest, cancellationToken);
        var isSealed = (await SealedMarking.SealedAmongAsync(db, [arrest.Id], cancellationToken)).Count > 0;
        var notOffered = juvenile ? rules.JuvenileNote : isSealed ? SealedMarking.OutwardMessage : null;
        var writerChooses = AffidavitFormChoice.WriterMayChoose(setting);
        var affidavits = new List<ArrestAffidavitDto>();
        foreach (var a in rows)
        {
            AffidavitDocument? document = null;
            var cannotPrint = a.IsSworn ? null : notOffered;
            if (!a.IsSworn && mayPrint && cannotPrint is null)
            {
                // What a print would say now. A part the reader may not open leaves the list unknown; the print itself would be refused.
                try
                {
                    var built = await builder.BuildAsync(a, cancellationToken);
                    if (await AffidavitAccess.HasSealedPartAsync(db, built, cancellationToken))
                        cannotPrint = SealedMarking.OutwardMessage;
                    else
                        document = built;
                }
                catch (DomainException refused) when (refused.Code == AffidavitDocumentBuilder.ProtectedAccusedCode) { cannotPrint = refused.Message; }
                catch (UnauthorizedAccessException) { }
            }

            var replacement = rows.LastOrDefault(r => r.ReplacesAffidavitId == a.Id);
            var kept = files.Where(f => f.AffidavitId == a.Id && (!a.IsSworn || f.Id == a.SignedFileId)).OrderByDescending(f => f.CreatedAtUtc);
            affidavits.Add(new ArrestAffidavitDto(
                a.Id, a.Number,
                !a.IsSworn ? "Draft" : replacement is { IsSworn: true } ? "Replaced" : "Sworn",
                rows.FirstOrDefault(r => r.Id == a.ReplacesAffidavitId)?.Number,
                replacement?.Number,
                statements[a.NarrativeId],
                a.IsSworn ? a.ChargeLines : [.. a.ChargeLines.Where(ofArrest.Contains)],
                AffiantIsWriter: a.AffiantUserId is not null && (!a.IsSworn || a.AffiantUserId != arresting?.UserId),
                a.AffiantUserId,
                a.IsSworn ? Named(a.AffiantName, a.AffiantBadge)
                    : a.AffiantUserId is { } writer ? Named(Person(writer), badges.GetValueOrDefault(writer))
                    : Named(arresting?.Name, arresting?.BadgeNumber),
                a.IsSworn ? a.SwornForm! : AffidavitFormChoice.For(setting, a.Form),
                // A choice from when the agency let the writer choose no longer counts, so no screen sends it back.
                writerChooses ? a.Form : null,
                document?.Missing,
                cannotPrint,
                PrintsAsDraft: document?.IsDraft ?? false,
                [.. kept.Select(f => new AffidavitPrintDto(f.Id, f.OutputNumber, Time(f.CreatedAtUtc), Person(f.PrintedByUserId), f.Form,
                    a.IsSworn ? true : document is null ? null : !document.IsDraft && document.Fingerprints.Whole == f.Fingerprint && document.Form == f.Form,
                    CanOpen: opensPrints && (f.IncidentId is not { } printedFor || open.Contains(printedFor))))],
                !a.IsSworn ? null : new AffidavitSwornDto(
                    a.SignedHow!, Time(a.SwornAtUtc!.Value), a.OathGiverName, a.OathGiverTitle, a.DeclarationCounty,
                    files.Any(f => f.Id == a.SignedFileId) ? a.SignedFileId : null,
                    Person(a.MarkedSwornByUserId), Time(a.MarkedSwornAtUtc!.Value), a.CorrectionReason,
                    a.CorrectedByUserId is null ? null : Person(a.CorrectedByUserId), a.CorrectedAtUtc is { } corrected ? Time(corrected) : null,
                    a.FirstSwornAtUtc is not { } first ? null
                        : new AffidavitFirstMarkingDto(Time(first), a.FirstOathGiverName, a.FirstOathGiverTitle, a.FirstDeclarationCounty))));
        }

        var canWrite = currentUser.HasPermission(Permissions.RecordsWrite);
        if (canWrite)
        {
            try { await IncidentNarrativeGuard.EnsureMayWriteArrestAsync(db, currentUser, arrest.Id, cancellationToken); }
            catch (Exception refused) when (refused is UnauthorizedAccessException or DomainException) { canWrite = false; }
        }
        IReadOnlyList<AffidavitChargeLineDto> lines = !currentUser.HasPermission(Permissions.ChargeRead) ? []
            : [.. (await sender.Send(new GetChargesByArrestQuery(arrest.Id), cancellationToken)).Where(c => c.ArrestLine is not null)
                .Select(c => new AffidavitChargeLineDto(c.ArrestLine!.LineId, c.OffenseName, c.StatuteLabel, c.LevelLabel))];

        return new ArrestAffidavitsDto(
            rules.Title, canWrite, notOffered, writerChooses,
            AffidavitFormChoice.For(setting, null), rules.OathGiverTitles, rules.OathNote, lines,
            Named(arresting?.Name, arresting?.BadgeNumber), AgencyTimeZone.IanaId(zone), affidavits);
    }

    /// <summary>
    /// Those of <paramref name="incidentIds"/>, each one that a kept print was made for, that the caller may read. One deleted since is asked about as
    /// though it were not: who may open what was signed does not change with it, and nobody could open a sworn affidavit otherwise.
    /// </summary>
    internal static async Task<IReadOnlySet<Guid>> OpenIncidentsAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (incidentIds.Count == 0 || !user.HasPermission(Permissions.IncidentRead) || !access.CanReadIncidents || access.AgencyId == Guid.Empty)
            return new HashSet<Guid>();
        // As WhereVisibleTo, but for the deletion.
        return await db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(i => i.AgencyId == access.AgencyId && incidentIds.Contains(i.Id))
            .WhereRestrictionsAllow(access, i => i.Id, i => i.OwningUnitId)
            .WhereInReadScope(access, RestrictableRecordTypes.Incident, i => i.Id, i => i.OwningUnitId)
            .Select(i => i.Id).ToHashSetAsync(cancellationToken);
    }
}

public sealed class StartArrestAffidavitHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<StartArrestAffidavitCommand, Guid>
{
    public async Task<Guid> Handle(StartArrestAffidavitCommand request, CancellationToken cancellationToken)
    {
        var arrest = await AffidavitAccess.WritableArrestAsync(db, currentUser, request.ArrestId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, arrest.AgencyId, cancellationToken);
        var rules = settings.State.Affidavit;
        await AffidavitAccess.EnsureNotSealedAsync(db, arrest, cancellationToken);
        await AffidavitAccess.EnsureNotJuvenileAsync(db, settings, arrest, cancellationToken);

        ArrestAffidavit? replaces = null;
        var text = "";
        if (request.ReplacesAffidavitId is { } replacedId)
        {
            replaces = await AffidavitAccess.FindAsync(db, arrest.Id, replacedId, cancellationToken);
            var others = await db.ArrestAffidavits.AsNoTracking().Where(a => a.ReplacesAffidavitId == replacedId).Select(a => a.NarrativeId).ToListAsync(cancellationToken);
            if (await db.Narratives.AsNoTracking().AnyAsync(n => others.Contains(n.Id), cancellationToken))
                throw new DomainException(ArrestAffidavit.CodePrefix + "replaces.already", "Another affidavit already replaces that one. Change that one, or replace it once it is sworn.");
            // It starts from what was sworn to, so the writer corrects the mistake and retypes nothing.
            text = await db.Narratives.AsNoTracking().Where(n => n.Id == replaces.NarrativeId).Select(n => n.Content).FirstAsync(cancellationToken);
        }

        // Numbers are never reused, so one whose statement was deleted still counts.
        var last = await db.ArrestAffidavits.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(a => a.ArrestId == arrest.Id).MaxAsync(a => (int?)a.Number, cancellationToken) ?? 0;
        var jurisdictionId = tenant.GetJurisdictionId();
        var narrative = new Narrative(jurisdictionId, $"{rules.Title} {last + 1}", text);
        var displayOrder = await db.NarrativeLinks
            .Where(l => l.JurisdictionId == jurisdictionId && l.OwnerType == NarrativeOwnerTypes.Arrest && l.OwnerId == arrest.Id)
            .CountAsync(cancellationToken);
        var affidavit = new ArrestAffidavit(jurisdictionId, arrest.AgencyId, arrest.Id, narrative.Id, last + 1, replaces);
        // The commonest affidavit alleges every charge of the arrest: all are ticked, and the writer takes off what does not belong.
        var lines = replaces is not null
            ? replaces.ChargeLines
            : await db.ArrestChargeLinks.AsNoTracking().Where(l => l.ArrestId == arrest.Id).OrderBy(l => l.Sequence).Select(l => l.Id).ToListAsync(cancellationToken);
        var stillThere = await db.ArrestChargeLinks.AsNoTracking().Where(l => l.ArrestId == arrest.Id).Select(l => l.Id).ToListAsync(cancellationToken);
        var affiant = replaces?.AffiantUserId == tenant.GetUserId()
            ? await AffidavitAccess.WriterAsAffiantAsync(db, arrest.Id, tenant.GetUserId(), cancellationToken) : null;
        var mayChoose = AffidavitFormChoice.WriterMayChoose(settings.Effective(ConfigurationKeys.AffidavitForm));
        affidavit.SetChoices([.. lines.Where(stillThere.Contains)], affiant, mayChoose ? replaces?.Form : null);

        db.Narratives.Add(narrative);
        db.NarrativeLinks.Add(new NarrativeLink(jurisdictionId, narrative.Id, NarrativeOwnerTypes.Arrest, arrest.Id, tenant.GetUserId(), displayOrder));
        db.ArrestAffidavits.Add(affidavit);
        await db.SaveChangesAsync(cancellationToken);
        return affidavit.Id;
    }
}

public sealed class SaveArrestAffidavitChoicesHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<SaveArrestAffidavitChoicesCommand>
{
    public async Task Handle(SaveArrestAffidavitChoicesCommand request, CancellationToken cancellationToken)
    {
        var arrest = await AffidavitAccess.WritableArrestAsync(db, currentUser, request.ArrestId, cancellationToken);
        var affidavit = await AffidavitAccess.FindAsync(db, arrest.Id, request.AffidavitId, cancellationToken);
        affidavit.EnsureNotSworn();

        var ofArrest = await db.ArrestChargeLinks.AsNoTracking().Where(l => l.ArrestId == arrest.Id).Select(l => l.Id).ToListAsync(cancellationToken);
        if (request.ChargeLineIds.Any(id => !ofArrest.Contains(id)))
            throw new DomainException(ArrestAffidavit.CodePrefix + "charge", "A charge that was ticked is no longer on this arrest. Read the affidavit again.");
        if (request.Form is not null && !AffidavitFormChoice.WriterMayChoose(await AffidavitFormChoice.SettingAsync(db, arrest.AgencyId, cancellationToken)))
            throw new DomainException(ArrestAffidavit.CodePrefix + "form.agency", "This agency's affidavits are sworn before somebody: the closing words are not chosen for one document.");

        // The affiant is the arresting officer, or the writer who says so; whoever made themselves one before stays until somebody else does.
        var affiant = !request.AffiantIsWriter ? null
            : affidavit.AffiantUserId ?? await AffidavitAccess.WriterAsAffiantAsync(db, arrest.Id, tenant.GetUserId(), cancellationToken);
        if (affidavit.SetChoices(request.ChargeLineIds, affiant, request.Form))
            await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class PrintArrestAffidavitHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage,
    IAffidavitRenderer renderer,
    TimeProvider? clock = null) : IRequestHandler<PrintArrestAffidavitCommand, AffidavitFileDto>
{
    /// <summary>The handling line in place of the agency's internal-copy marking: the affidavit is written for the court.</summary>
    public const string Marking = "For the court.";

    public async Task<AffidavitFileDto> Handle(PrintArrestAffidavitCommand request, CancellationToken cancellationToken)
    {
        var arrest = await AffidavitAccess.WritableArrestAsync(db, currentUser, request.ArrestId, cancellationToken);
        var affidavit = await AffidavitAccess.FindAsync(db, arrest.Id, request.AffidavitId, cancellationToken);
        if (affidavit.IsSworn)
            throw new DomainException(ArrestAffidavit.CodePrefix + "sworn.print",
                "This affidavit is sworn: what is kept is the print that was signed. Open it instead of printing it again.");
        await AffidavitAccess.EnsureNotSealedAsync(db, arrest, cancellationToken);
        await AffidavitAccess.EnsureNotJuvenileAsync(db, await AgencySettings.ReadAsync(db, arrest.AgencyId, cancellationToken), arrest, cancellationToken);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        var document = await new AffidavitDocumentBuilder(sender, db, tenant, currentUser, users, directory, printer).BuildAsync(affidavit, cancellationToken);
        await AffidavitAccess.EnsureNoSealedPartAsync(db, document, cancellationToken);

        // Marked as the arrest's own print is (PrintArrestReportHandler): an adult arrested for what they did as a child has a juvenile's record.
        var facts = new LinkedRecordFacts(db);
        await facts.LoadAsync([arrest.NameId], [], cancellationToken, [arrest.Id]);
        var containsJuvenile = facts.IsRestrictedAsJuvenile(arrest.Id) || ExportContext.WasJuvenile(
            [document.Arrest.AtTimeOfName?.DateOfBirth, facts.BirthOf(arrest.NameId)],
            [document.Arrest.ArrestedAt.Date, facts.ConductOfArrest(arrest.Id, printer.Zone)], printer.AdultCriminalAge);

        // The number first, in its own save: nothing else has changed on the context yet.
        var log = new RecordOutputLog(db, tenant, timeZones, clock);
        var reservation = await log.ReserveAsync(cancellationToken);
        // Nothing on it says that a court order is on the arrest or a report of it, as nothing does on any other paper that is read outside the
        // agency (NondisclosureMarking): the paper would tell its reader of the order.
        var header = await printer.HeaderAsync(reservation, request.Recipient, containsJuvenile, cancellationToken, marking: Marking);
        var report = new RecordReport(header, document.Title, document.RecordLabel, document.IsDraft ? "DRAFT" : null, document.Sections, []);

        // Drawn before the save: the file that is kept is the PDF that is handed out, and one that cannot be drawn is never logged.
        var content = renderer.Render(report);
        var output = log.AddPrint(reservation, RecordOutputs.ProbableCauseAffidavit, RecordOutputs.Pdf, "Arrest", arrest.Id,
            arrest.RecordNumber, [PrintSections.Front], request.Recipient);
        ArrestAffidavitFile? file = null;
        if (!document.IsDraft)
        {
            file = ArrestAffidavitFile.For(affidavit, output.Id, reservation.DisplayNumber, content, document.Fingerprints, document.Form, document.IncidentId,
                document.AffiantUserId, document.AffiantName!, document.AffiantBadge, reservation.UserId, reservation.AtUtc);
            db.ArrestAffidavitFiles.Add(file);
            // Marking another print as the signed one removes the rest, and one that saves in between would leave this file beside it.
            db.TouchConcurrencyToken(affidavit);
        }
        await db.SaveChangesAsync(cancellationToken);
        return new AffidavitFileDto(arrest.Id, affidavit.Id, file?.Id, report.FileName, content, reservation.DisplayNumber, file?.Sha256, document.IsDraft);
    }
}

public sealed class MarkArrestAffidavitSwornHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage,
    ILocalTimeEntryPolicyProvider? entryPolicies = null,
    TimeProvider? clock = null) : IRequestHandler<MarkArrestAffidavitSwornCommand>
{
    public const string ChangedCode = ArrestAffidavit.CodePrefix + "changed";

    public async Task Handle(MarkArrestAffidavitSwornCommand request, CancellationToken cancellationToken)
    {
        var arrest = await AffidavitAccess.WritableArrestAsync(db, currentUser, request.ArrestId, cancellationToken);
        var affidavit = await AffidavitAccess.FindAsync(db, arrest.Id, request.AffidavitId, cancellationToken);
        affidavit.EnsureNotSworn();
        await AffidavitAccess.EnsureNotSealedAsync(db, arrest, cancellationToken);
        await AffidavitAccess.EnsureNotJuvenileAsync(db, await AgencySettings.ReadAsync(db, arrest.AgencyId, cancellationToken), arrest, cancellationToken);
        // Read before the document is built and written with the marking: an edit or a delete of the statement that saves in between conflicts
        // with it, so the text that is locked is the text that was signed.
        var statement = await db.Narratives.FirstAsync(n => n.Id == affidavit.NarrativeId, cancellationToken);
        db.TouchConcurrencyToken(statement);
        var signed = await db.ArrestAffidavitFiles.FirstOrDefaultAsync(f => f.Id == request.FileId && f.AffidavitId == affidavit.Id, cancellationToken)
            ?? throw new DomainException(ArrestAffidavit.CodePrefix + "print.missing", "That print is not kept. Print the affidavit and have that print signed.");

        // What is kept is what was signed: the affidavit must still say what that print says.
        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        var now = await new AffidavitDocumentBuilder(sender, db, tenant, currentUser, users, directory, printer).BuildAsync(affidavit, cancellationToken);
        await AffidavitAccess.EnsureNoSealedPartAsync(db, now, cancellationToken);
        if (now.IsDraft || now.Form != signed.Form || now.Fingerprints.Whole != signed.Fingerprint)
            throw new DomainException(ChangedCode,
                "The statement, a charge or another part of the affidavit has changed since that print was made, so the affidavit no longer says what was signed. Put it back as it was printed, or print it again and have that print signed.");

        var marking = await AffidavitAccess.MarkingAsync(db, users, entryPolicies, arrest, was: null, request.SwornAt, request.EntryTimeZoneId,
            request.OathGiverUserId, request.OathGiverName, request.OathGiverTitle, request.DeclarationCounty, cancellationToken);
        affidavit.MarkSworn(signed, AffidavitSignings.Paper, marking, tenant.GetUserId(), (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);

        // The prints that were not signed are not the affidavit: their files go, and their rows in the output log stay.
        db.ArrestAffidavitFiles.RemoveRange(
            await db.ArrestAffidavitFiles.Where(f => f.AffidavitId == affidavit.Id && f.Id != signed.Id).ToListAsync(cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class CorrectArrestAffidavitMarkingHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IUserLookupService users,
    ILocalTimeEntryPolicyProvider? entryPolicies = null,
    TimeProvider? clock = null) : IRequestHandler<CorrectArrestAffidavitMarkingCommand>
{
    public async Task Handle(CorrectArrestAffidavitMarkingCommand request, CancellationToken cancellationToken)
    {
        var arrest = await AffidavitAccess.WritableArrestAsync(db, currentUser, request.ArrestId, cancellationToken);
        var affidavit = await AffidavitAccess.FindAsync(db, arrest.Id, request.AffidavitId, cancellationToken);
        var marking = await AffidavitAccess.MarkingAsync(db, users, entryPolicies, arrest, affidavit.SwornAtUtc, request.SwornAt, request.EntryTimeZoneId,
            request.OathGiverUserId, request.OathGiverName, request.OathGiverTitle, request.DeclarationCounty, cancellationToken);
        var printedAt = await db.ArrestAffidavitFiles.AsNoTracking().Where(f => f.Id == affidavit.SignedFileId)
            .Select(f => (DateTime?)f.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken);
        affidavit.CorrectMarking(marking, request.Reason, printedAt, tenant.GetUserId(), (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class GetArrestAffidavitFileHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<GetArrestAffidavitFileQuery, AffidavitFileDto>
{
    public const string PseudonymCode = ArrestAffidavit.CodePrefix + "pseudonym";

    public async Task<AffidavitFileDto> Handle(GetArrestAffidavitFileQuery request, CancellationToken cancellationToken)
    {
        var arrest = await AffidavitAccess.ArrestAsync(db, request.ArrestId, cancellationToken);
        var file = await db.ArrestAffidavitFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == request.FileId && f.ArrestId == arrest.Id, cancellationToken)
            ?? throw new InvalidOperationException(AffidavitAccess.NotFound);
        var affidavit = await AffidavitAccess.FindAsync(db, arrest.Id, file.AffidavitId, cancellationToken);

        // It holds what a print holds, so it is opened by whoever could print it: the build refuses for a part of today's, and the incident it
        // was printed for is asked about by itself, since the arrest can have another one now.
        if (file.IncidentId is { } printedFor
            && !(await GetArrestAffidavitsHandler.OpenIncidentsAsync(db, currentUser, [printedFor], cancellationToken)).Contains(printedFor))
            throw new UnauthorizedAccessException(AffidavitDocumentBuilder.NotOpenMessage);

        // A print of today reads the same for everybody; this file reads as it did on its day, which can be before a victim had a pseudonym, or
        // before a place was known to be somebody's. What it says is compared, never what the affidavit says now: that can have been put right.
        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        AffidavitFingerprints? today = null;
        try
        {
            today = (await new AffidavitDocumentBuilder(sender, db, tenant, currentUser, users, directory, printer).BuildAsync(affidavit, cancellationToken)).Fingerprints;
        }
        catch (DomainException refused) when (refused.Code == AffidavitDocumentBuilder.ProtectedAccusedCode)
        {
        }
        var samePlaces = today?.Places == file.PlacesFingerprint;
        if (!samePlaces || today?.Statement != file.StatementFingerprint)
        {
            var incidents = (await PrintPseudonyms.IncidentsOfArrestsAsync(db, [arrest.Id], cancellationToken))[arrest.Id].Select(i => (Guid?)i)
                .Append(file.IncidentId).ToList();
            var hidden = !(await ScreenPseudonyms.LoadAsync(db, currentUser, incidents, cancellationToken)).For(incidents).SeesTrueName
                // A place can have the name of somebody protected on any other report.
                || (!samePlaces && await ScreenPseudonyms.HidesAnyoneAsync(db, currentUser, cancellationToken));
            if (hidden)
                throw new DomainException(PseudonymCode,
                    "This print can hold a name or an address that was protected after it was made. Only a user who may see protected victims' names can open it.");
        }

        var number = string.IsNullOrWhiteSpace(arrest.ArrestNum) ? arrest.RecordNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) : arrest.ArrestNum;
        var name = string.Concat($"Arrest-{number}-affidavit-{affidavit.Number}-{file.OutputNumber}".Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        return new AffidavitFileDto(arrest.Id, affidavit.Id, file.Id, name + ".pdf", file.Content, file.OutputNumber, file.Sha256, IsDraft: false);
    }
}
