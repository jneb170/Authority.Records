using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Charges.Queries.GetChargesByArrest;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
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
            .Select(f => new { f.Id, f.AffidavitId, f.OutputNumber, f.Fingerprint, f.Form, f.CreatedAtUtc, f.PrintedByUserId })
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

        var affidavits = new List<ArrestAffidavitDto>();
        foreach (var a in rows)
        {
            AffidavitDocument? document = null;
            string? cannotPrint = null;
            if (!a.IsSworn && mayPrint)
            {
                // What a print would say now. A part the reader may not open leaves the list unknown; the print itself would be refused.
                try { document = await builder.BuildAsync(a, cancellationToken); }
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
                a.ChargeLines,
                AffiantIsWriter: a.AffiantUserId is not null && (!a.IsSworn || a.AffiantUserId != arresting?.UserId),
                a.AffiantUserId,
                a.IsSworn ? Named(a.AffiantName, a.AffiantBadge)
                    : a.AffiantUserId is { } writer ? Named(Person(writer), badges.GetValueOrDefault(writer))
                    : Named(arresting?.Name, arresting?.BadgeNumber),
                a.IsSworn ? a.SwornForm! : AffidavitFormChoice.For(setting, a.Form),
                a.Form,
                document?.Missing,
                cannotPrint,
                PrintsAsDraft: document?.IsDraft ?? false,
                [.. kept.Select(f => new AffidavitPrintDto(f.Id, f.OutputNumber, Time(f.CreatedAtUtc), Person(f.PrintedByUserId), f.Form,
                    a.IsSworn ? true : document is null ? null : !document.IsDraft && document.Fingerprint == f.Fingerprint && document.Form == f.Form))],
                !a.IsSworn ? null : new AffidavitSwornDto(
                    a.SignedHow!, Time(a.SwornAtUtc!.Value), a.OathGiverName, a.OathGiverTitle, a.DeclarationCounty, a.SignedFileId!.Value,
                    Person(a.MarkedSwornByUserId), Time(a.MarkedSwornAtUtc!.Value), a.CorrectionReason,
                    a.CorrectedByUserId is null ? null : Person(a.CorrectedByUserId), a.CorrectedAtUtc is { } corrected ? Time(corrected) : null)));
        }

        var juvenile = await JuvenileCustody.IsAsync(db, settings, arrest, cancellationToken);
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
            rules.Title, canWrite, juvenile ? rules.JuvenileNote : null, AffidavitFormChoice.WriterMayChoose(setting),
            AffidavitFormChoice.For(setting, null), rules.OathGiverTitles, rules.OathLaw, rules.DeclarationLaw, lines,
            Named(arresting?.Name, arresting?.BadgeNumber), AgencyTimeZone.IanaId(zone), affidavits);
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
        if (await JuvenileCustody.IsAsync(db, settings, arrest, cancellationToken))
            throw new DomainException(ArrestAffidavit.CodePrefix + "juvenile", rules.JuvenileNote);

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
        affidavit.SetChoices([.. lines.Where(stillThere.Contains)], replaces?.AffiantUserId == tenant.GetUserId() ? replaces.AffiantUserId : null, replaces?.Form);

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
        var affiant = !request.AffiantIsWriter ? (Guid?)null : affidavit.AffiantUserId ?? tenant.GetUserId();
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
    IAffidavitRenderer renderer) : IRequestHandler<PrintArrestAffidavitCommand, AffidavitFileDto>
{
    /// <summary>The handling line in place of the agency's internal-copy marking: the affidavit is written for the court.</summary>
    public const string Marking = "For the court.";

    public async Task<AffidavitFileDto> Handle(PrintArrestAffidavitCommand request, CancellationToken cancellationToken)
    {
        var arrest = await AffidavitAccess.WritableArrestAsync(db, currentUser, request.ArrestId, cancellationToken);
        var affidavit = await AffidavitAccess.FindAsync(db, arrest.Id, request.AffidavitId, cancellationToken);
        if (affidavit.IsSworn)
            throw new DomainException(ArrestAffidavit.CodePrefix + "sworn.print",
                "This affidavit is sworn: what is kept is the paper that was signed. Open its signed print instead of printing it again.");

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        var document = await new AffidavitDocumentBuilder(sender, db, tenant, currentUser, users, directory, printer).BuildAsync(affidavit, cancellationToken);

        // The number first, in its own save: nothing else has changed on the context yet.
        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        var header = await printer.HeaderAsync(reservation, request.Recipient, containsJuvenile: false, cancellationToken, marking: Marking,
            restricted: await NondisclosureMarking.ForRecordAsync(db, arrest.Id, cancellationToken));
        var report = new RecordReport(header, document.Title, document.RecordLabel, document.IsDraft ? "DRAFT" : null, document.Sections, []);

        // Drawn before the save: the file that is kept is the PDF that is handed out, and one that cannot be drawn is never logged.
        var content = renderer.Render(report);
        var output = log.AddPrint(reservation, RecordOutputs.ProbableCauseAffidavit, RecordOutputs.Pdf, "Arrest", arrest.Id,
            arrest.RecordNumber, [PrintSections.Front], request.Recipient);
        ArrestAffidavitFile? file = null;
        if (!document.IsDraft)
        {
            file = ArrestAffidavitFile.For(affidavit, output.Id, reservation.DisplayNumber, content, document.Fingerprint, document.Form,
                document.AffiantUserId, document.AffiantName!, document.AffiantBadge, reservation.UserId, reservation.AtUtc);
            db.ArrestAffidavitFiles.Add(file);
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
        var signed = await db.ArrestAffidavitFiles.FirstOrDefaultAsync(f => f.Id == request.FileId && f.AffidavitId == affidavit.Id, cancellationToken)
            ?? throw new DomainException(ArrestAffidavit.CodePrefix + "print.missing", "That print is not kept. Print the affidavit and have that print signed.");

        // What is kept is what was signed: the affidavit must still say what that print says.
        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        var now = await new AffidavitDocumentBuilder(sender, db, tenant, currentUser, users, directory, printer).BuildAsync(affidavit, cancellationToken);
        if (now.IsDraft || now.Form != signed.Form || now.Fingerprint != signed.Fingerprint)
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
        affidavit.CorrectMarking(marking, request.Reason, tenant.GetUserId(), (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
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

        // It holds what a print holds, so it is opened by whoever could print it. A print reads the same for everybody; this file reads
        // as it did on its day, which can be before a victim of a linked incident had a pseudonym. Then it is opened only by a reader
        // whose screens show them the statement and the accused as recorded.
        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        bool asToday;
        string? accused = null;
        try
        {
            var today = await new AffidavitDocumentBuilder(sender, db, tenant, currentUser, users, directory, printer).BuildAsync(affidavit, cancellationToken);
            asToday = today.Fingerprint == file.Fingerprint;
            accused = ReportPrinter.PersonName(today.Arrest.AtTimeOfName, today.Arrest.SuspectName);
        }
        catch (DomainException refused) when (refused.Code == AffidavitDocumentBuilder.ProtectedAccusedCode)
        {
            asToday = false;
        }
        if (!asToday)
        {
            var incidents = (await PrintPseudonyms.IncidentsOfArrestsAsync(db, [arrest.Id], cancellationToken))[arrest.Id].Select(i => (Guid?)i).ToList();
            var screen = (await ScreenPseudonyms.LoadAsync(db, currentUser, incidents, cancellationToken)).For(incidents);
            var statement = await db.Narratives.AsNoTracking().Where(n => n.Id == affidavit.NarrativeId)
                .Select(n => new { n.Title, n.Content }).FirstAsync(cancellationToken);
            // With no name of the accused to hand (they are a protected victim now), the file is kept from whoever any name is kept from.
            var hidden = accused is null
                ? !currentUser.HasPermission(Permissions.RecordsPseudonym)
                : new[] { statement.Title, statement.Content, accused }.Any(t => !string.Equals(screen.Text(t), t, StringComparison.Ordinal));
            if (hidden)
                throw new DomainException(PseudonymCode,
                    "This print was made before a victim on a linked incident had a pseudonym, so it may hold their name. Only a user who may see the victim's name can open it.");
        }

        var number = string.IsNullOrWhiteSpace(arrest.ArrestNum) ? arrest.RecordNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) : arrest.ArrestNum;
        var name = string.Concat($"Arrest-{number}-affidavit-{affidavit.Number}-{file.OutputNumber}".Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        return new AffidavitFileDto(arrest.Id, affidavit.Id, file.Id, name + ".pdf", file.Content, file.OutputNumber, file.Sha256, IsDraft: false);
    }
}
