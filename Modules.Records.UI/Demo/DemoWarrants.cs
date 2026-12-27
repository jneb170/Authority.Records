using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Warrants;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Warrants on seeded names (roadmap 1.16, PR 3), one of each case a reader meets, dated from the seeding day:
/// <list type="bullet">
/// <item>an active felony warrant, armed and dangerous, entered in TCIC and validated;</item>
/// <item>an active capias pro fine for a Class C failure to appear, kept in the local file only (not entered, so no check applies);</item>
/// <item>the burglary warrant in the demo story, served by Marcus Carter's seeded arrest (or in custody, if that arrest is
/// not finalized);</item>
/// <item>a municipal failure-to-appear warrant recalled when the defendant appeared, cancelled in TCIC;</item>
/// <item>a sealed active warrant (a sealed indictment);</item>
/// <item>an active warrant entered in TCIC long ago and overdue for validation;</item>
/// <item>a served warrant still recorded as in TCIC (the clear pending);</item>
/// <item>a courtesy warrant another agency enters;</item>
/// <item>an active warrant whose subject another agency holds for pickup.</item>
/// </list>
/// Built with the domain factory and the aggregate's methods, which apply every rule of the warrant, so the seed does not
/// depend on the demo admin's roles. Everyone in them is synthetic. Runs once per agency.
/// </summary>
internal static class DemoWarrants
{
    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            if (await db.Warrants.IgnoreQueryFilters().AnyAsync(w => w.AgencyId == agencyId))
                return;

            var sender = sp.GetRequiredService<ISender>();
            foreach (var type in new[] { PicklistTypes.WarrantType, PicklistTypes.WarrantCaution, PicklistTypes.WarrantBondType,
                         PicklistTypes.WarrantAttemptResult })
                await sender.Send(new SeedDefaultPicklistItemsCommand(type));

            var userId = sp.GetRequiredService<IModificationContext>().UserId;
            await new Seeding(db, jurisdictionId, agencyId, userId).RunAsync(logger);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the seeded warrants.");
        }
    }

    private sealed class Seeding(AppDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId)
    {
        private readonly DateOnly _today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

        private DateTime DaysAgoUtc(int days, int hour = 15) =>
            _today.AddDays(-days).ToDateTime(new TimeOnly(hour, 0), DateTimeKind.Utc);

        public async Task RunAsync(ILogger logger)
        {
            await TryAsync(logger, "the armed and dangerous felony warrant", async () =>
            {
                var w = await WarrantAsync(TexasWarrantTypes.ArrestWarrant, ("Doyle", "Kevin"), "W-25-03318", "Demo County District Court, Division 1",
                    WarrantLevel.Felony, "Aggravated assault with a deadly weapon", "1314", 40, cautions: [NcicCautionCodes.ArmedAndDangerous, "05"],
                    bond: 75_000m, extradition: ExtraditionLimit.Full);
                w.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, _today.AddDays(-39), ByText: "TCIC operator, dispatch", Number: "W123456789"), userId, _today);
                w.RecordValidation(new(_today.AddDays(-5), WarrantValidationContact.Court, WarrantValidationOutcome.StillValid, "Demo County District Clerk"), userId, _today);
                return w;
            });
            await TryAsync(logger, "the capias pro fine", async () =>
                await WarrantAsync(TexasWarrantTypes.CapiasProFine, ("Simmons", "Tyler"), "CPF-26-01142", "Plano Municipal Court",
                    WarrantLevel.Misdemeanor, "Failure to appear (traffic citation)", "5015", 12, cautions: [],
                    bond: 412m, extradition: ExtraditionLimit.InStatePickupOnly, limits: "Demo County only",
                    owner: WarrantStateFileOwner.NotEntered, notEntered: "Class C fine-only warrant kept in the local file"));
            await TryAsync(logger, "the served burglary warrant", async () =>
            {
                var subjectId = await NameAsync("Carter", "Marcus");
                var arrest = await db.Arrests.AsNoTracking()
                    .Where(a => a.AgencyId == agencyId && a.NameId == subjectId && a.IsFinalized)
                    .OrderByDescending(a => a.ArrestedAt)
                    .Select(a => new { a.Id, a.ArrestedAtUtc })
                    .FirstOrDefaultAsync();
                // Signed the day before the arrest, and served by it.
                var servedAt = arrest?.ArrestedAtUtc ?? DaysAgoUtc(2, 14);
                var issued = DemoBurglary.LocalDate(DemoBurglary.WarrantSignedUtc(servedAt));
                var w = await WarrantAsync(TexasWarrantTypes.ArrestWarrant, ("Carter", "Marcus"), "W-26-00871", "Demo County District Court, Division 2",
                    WarrantLevel.Felony, "Burglary of a building", "2299", _today.DayNumber - issued.DayNumber, cautions: [], bond: 20_000m,
                    extradition: ExtraditionLimit.Full);
                w.RecordService(arrest is { Id: var id }
                    ? new(WarrantServiceMethod.Arrested, servedAt, ArrestId: id, ByText: DemoOfficers.WarrantServedBy, Place: "Quarry Bend Apartments")
                    : new(WarrantServiceMethod.ServedInCustody, servedAt, ByText: DemoOfficers.WarrantServedBy, Note: "Served at the county jail."),
                    userId, DateTime.UtcNow);
                return w;
            });
            await TryAsync(logger, "the recalled failure-to-appear warrant", async () =>
            {
                var w = await WarrantAsync(TexasWarrantTypes.JusticeOrMunicipalWarrant, ("Reyes", "Anthony"), "FTA-26-00390", "Plano Municipal Court",
                    WarrantLevel.Misdemeanor, "Failure to appear (no insurance)", "5015", 30, cautions: [], bond: 300m,
                    extradition: ExtraditionLimit.InStatePickupOnly, limits: "Demo County only");
                w.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, _today.AddDays(-29), ByText: "TCIC operator, dispatch"), userId, _today);
                w.RecordStatus(new(WarrantStatusKind.Recalled, _today.AddDays(-3), _today.AddDays(-3), WarrantSource.Clerk,
                    Note: "Defendant appeared voluntarily and set a payment plan (CCP art. 45A.104(g))."), userId, _today);
                w.RecordStateFileEntry(new(WarrantStateFileEntryKind.Cancelled, _today.AddDays(-3), ByText: "TCIC operator, dispatch"), userId, _today);
                return w;
            });
            await TryAsync(logger, "the sealed warrant", async () =>
            {
                var w = await WarrantAsync(TexasWarrantTypes.Capias, ("Kim", "Jason"), "SI-26-00017", "Demo County District Court, Division 3",
                    WarrantLevel.Felony, "Securing execution of document by deception", "2699", 6, cautions: [], bond: null,
                    extradition: ExtraditionLimit.Full);
                w.Seal("Sealed indictment: co-defendants not yet arrested", new Domain.Common.Implementations.UserModificationContext(userId));
                return w;
            });
            await TryAsync(logger, "the warrant overdue for validation", async () =>
            {
                var w = await WarrantAsync(TexasWarrantTypes.CommunitySupervisionViolation, ("Morales", "Luis"), "MTR-25-00222", "Demo County Court at Law No. 1",
                    WarrantLevel.Misdemeanor, "Violation of community supervision", "5012", 200, cautions: [], bond: null,
                    extradition: ExtraditionLimit.SurroundingStatesOnly);
                w.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, _today.AddDays(-199), ByText: "TCIC operator, dispatch"), userId, _today);
                return w;
            });
            await TryAsync(logger, "the served warrant still in TCIC", async () =>
            {
                var w = await WarrantAsync(TexasWarrantTypes.ArrestWarrant, ("Hollis", "Raymond"), "W-26-00655", "Demo County Court at Law No. 2",
                    WarrantLevel.Misdemeanor, "Assault causing bodily injury", "1313", 21, cautions: ["50"], bond: 2_500m,
                    extradition: ExtraditionLimit.InStatePickupOnly, limits: "Texas only");
                w.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, _today.AddDays(-20), ByText: "TCIC operator, dispatch"), userId, _today);
                w.RecordService(new(WarrantServiceMethod.ServedInCustody, DaysAgoUtc(1, 10), ByText: "Demo County Detention Center"), userId, DateTime.UtcNow);
                return w;
            });
            await TryAsync(logger, "the courtesy warrant", async () =>
                await WarrantAsync("FUGITIVE", ("Nguyen", "Daniel"), "DC-26-14421", "Ridgeway County Criminal Court No. 3",
                    WarrantLevel.Misdemeanor, "Theft of property", "2399", 15, cautions: [], bond: 1_500m,
                    extradition: ExtraditionLimit.InStatePickupOnly, limits: "Texas only",
                    owner: WarrantStateFileOwner.OtherAgency, ownerName: "Ridgeway County Sheriff's Office"));
            await TryAsync(logger, "the located warrant", async () =>
            {
                var w = await WarrantAsync(TexasWarrantTypes.ArrestWarrant, ("Foster", "Jessica"), "W-26-00912", "Demo County Court at Law No. 4",
                    WarrantLevel.Misdemeanor, "Criminal mischief", "2999", 14, cautions: [], bond: 1_000m,
                    extradition: ExtraditionLimit.InStatePickupOnly, limits: "Texas only");
                w.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, _today.AddDays(-13), ByText: "TCIC operator, dispatch"), userId, _today);
                w.RecordLocate(new("Lakeview County Sheriff's Office", _today.AddDays(-1), "LCSO-26-5531", "Pickup by transport unit"), userId, _today);
                return w;
            });
        }

        private async Task TryAsync(ILogger logger, string what, Func<Task<Warrant>> build)
        {
            try
            {
                db.Warrants.Add(await build());
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                db.ChangeTracker.Clear();
                logger.LogWarning(ex, "Demo dataset: could not add {Warrant}.", what);
            }
        }

        private async Task<Warrant> WarrantAsync(
            string typeValue, (string Last, string First) subject, string number, string court, WarrantLevel level, string offense,
            string ncicOffense, int daysAgo, IReadOnlyList<string> cautions, decimal? bond, ExtraditionLimit extradition,
            string? limits = null, WarrantStateFileOwner owner = WarrantStateFileOwner.ThisAgency, string? ownerName = null,
            string? notEntered = null)
        {
            var subjectId = await NameAsync(subject.Last, subject.First)
                ?? throw new InvalidOperationException($"The seeded name {subject.Last}, {subject.First} is missing.");
            var cautionIds = new List<Guid>();
            foreach (var caution in cautions)
                cautionIds.Add(await PicklistAsync(PicklistTypes.WarrantCaution, caution));

            var issued = _today.AddDays(-daysAgo);
            return new WarrantFactory().Create(jurisdictionId, agencyId, new WarrantDetails
            {
                TypeId = await PicklistAsync(PicklistTypes.WarrantType, typeValue),
                WarrantNumber = number,
                CourtCaseNumber = number.Replace("W-", "CR-", StringComparison.Ordinal),
                IssuingCourtName = court,
                IssuingState = "TX",
                IssuedOn = issued,
                ReceivedOn = issued,
                SubjectNameId = subjectId,
                SubjectNameAsOnWarrant = $"{subject.Last.ToUpperInvariant()}, {subject.First.ToUpperInvariant()}",
                Level = level,
                Charges = [new(null, offense, 1, ncicOffense)],
                BondKind = bond is null ? WarrantBondKind.NoBond : WarrantBondKind.Amount,
                BondAmount = bond,
                BondTypeId = bond is null ? null : await PicklistAsync(PicklistTypes.WarrantBondType, "Surety"),
                CautionIds = cautionIds,
                CautionNote = cautions.Count > 0 ? "Per the issuing agency's report." : null,
                Extradition = extradition,
                ExtraditionLimits = limits,
                StateFileOwner = owner,
                OwnerAgencyName = ownerName,
                NotEnteredReason = notEntered,
                PaperLocation = "Warrants cabinet, records unit",
            }, _today, userId);
        }

        private async Task<Guid> PicklistAsync(string type, string value) =>
            await db.PicklistItems.AsNoTracking()
                .Where(p => p.PicklistType == type && p.Value == value && p.IsActive && p.AgencyId == agencyId)
                .Select(p => p.Id)
                .FirstAsync();

        private async Task<Guid?> NameAsync(string last, string first) =>
            await db.Names.AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null)
                .Where(n => n.LastOrBusinessName == last.ToUpper() || n.LastOrBusinessName == last)
                .Where(n => n.FirstName == first.ToUpper() || n.FirstName == first)
                .OrderBy(n => n.RecordNumber) // the seeded person, not a visitor's later namesake
                .Select(n => (Guid?)n.Id)
                .FirstOrDefaultAsync();
    }
}
