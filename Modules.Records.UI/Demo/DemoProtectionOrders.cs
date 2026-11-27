using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ProtectionOrders;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Protection orders on seeded names (roadmap 1.18, PR 3), one of each status a reader meets, dated from the seeding day:
/// <list type="bullet">
/// <item>a magistrate's order for emergency protection, in effect and served at magistration;</item>
/// <item>a temporary ex parte order expiring soon and not yet served (its sentence cites Penal Code 25.07(a));</item>
/// <item>an expired emergency order;</item>
/// <item>a protective order the court vacated;</item>
/// <item>a protective order past its stated expiry, with the respondent recorded as confined;</item>
/// <item>a victim's protective order that states no period.</item>
/// </list>
/// The demo admin does not hold <c>protection-order.write</c> (Records and Supervisor do), so the orders are built with the
/// domain factory and the aggregate's own methods, which apply every rule of the order. Everyone in them is synthetic.
/// Runs once per agency: when the agency has an order, it is left as it is.
/// </summary>
internal static class DemoProtectionOrders
{
    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            if (await db.ProtectionOrders.IgnoreQueryFilters().AnyAsync(o => o.AgencyId == agencyId))
                return;

            var sender = sp.GetRequiredService<ISender>();
            foreach (var type in new[] { PicklistTypes.ProtectionOrderType, PicklistTypes.ProtectionOrderCondition,
                         PicklistTypes.ProtectionOrderRelationship, PicklistTypes.ProtectionOrderServiceMethod })
                await sender.Send(new SeedDefaultPicklistItemsCommand(type));

            var userId = sp.GetRequiredService<IModificationContext>().UserId;
            await new Seeding(db, jurisdictionId, agencyId, userId).RunAsync(logger);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the seeded protection orders.");
        }
    }

    private sealed class Seeding(AppDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId)
    {
        private readonly IModificationContext _context = new Domain.Common.Implementations.UserModificationContext(userId);
        private readonly DateOnly _today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

        public async Task RunAsync(ILogger logger)
        {
            await TryAsync(logger, "the emergency order in effect", async () =>
            {
                var issued = _today.AddDays(-10);
                var order = await OrderAsync(TexasProtectionOrderTypes.EmergencyProtection, ("Doyle", "Kevin"), ("Patel", "Priya"),
                    "FormerDatingPartner", issued, new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, issued.AddDays(75)),
                    ProtectionOrderSource.Magistrate, "Magistrate, Collin County Jail", withStayAway: true);
                order.RecordService(new(null, ProtectionOrderServiceOutcome.Served, issued, new TimeOnly(9, 40),
                    await PicklistAsync(PicklistTypes.ProtectionOrderServiceMethod, "AtMagistration"),
                    ServedByText: "Magistrate's designee at magistration"), _context, _today);
                return order;
            });

            await TryAsync(logger, "the temporary ex parte order", async () =>
            {
                var issued = _today.AddDays(-12);
                var order = await OrderAsync(TexasProtectionOrderTypes.TemporaryExParte, ("Simmons", "Tyler"), ("Foster", "Jessica"),
                    "DatingPartner", issued, new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, issued.AddDays(18)),
                    ProtectionOrderSource.CourtOrClerk, "County Court at Law No. 4", withStayAway: true);
                order.RecordService(new(null, ProtectionOrderServiceOutcome.NotServed, issued.AddDays(2),
                    ServedByText: "Constable, Precinct 3", Notes: "No one at the address given."), _context, _today);
                return order;
            });

            await TryAsync(logger, "the expired emergency order", async () =>
            {
                var issued = _today.AddDays(-120);
                return await OrderAsync(TexasProtectionOrderTypes.EmergencyProtection, ("Reyes", "Anthony"), ("Brooks", "Hannah"),
                    "FormerDatingPartner", issued, new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, issued.AddDays(61)),
                    ProtectionOrderSource.Magistrate, "Magistrate, Collin County Jail", withStayAway: false);
            });

            await TryAsync(logger, "the vacated protective order", async () =>
            {
                var issued = _today.AddDays(-200);
                var order = await OrderAsync(TexasProtectionOrderTypes.ProtectiveOrder, ("Carter", "Marcus"), ("Alvarez", "Sofia"),
                    "Spouse", issued, new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, issued.AddDays(730)),
                    ProtectionOrderSource.CourtOrClerk, "380th District Court", withStayAway: true);
                order.RecordService(new(null, ProtectionOrderServiceOutcome.Served, issued.AddDays(1),
                    ServedByText: "Collin County Sheriff's Office"), _context, _today);
                order.Terminate(new(ProtectionOrderTerminationKind.Vacated, _today.AddDays(-20), _today.AddDays(-19),
                    ProtectionOrderSource.CourtOrClerk, "380th District Court"), _context, _today);
                return order;
            });

            await TryAsync(logger, "the protective order past its stated expiry", async () =>
            {
                var issued = _today.AddDays(-740);
                var order = await OrderAsync(TexasProtectionOrderTypes.ProtectiveOrder, ("Hollis", "Raymond"), ("Whitaker", "Eleanor"),
                    "Child", issued, new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, issued.AddDays(730)),
                    ProtectionOrderSource.CourtOrClerk, "County Court at Law No. 2", withStayAway: true);
                order.RecordService(new(null, ProtectionOrderServiceOutcome.Served, issued.AddDays(3),
                    ServedByText: "Collin County Sheriff's Office"), _context, _today);
                order.RecordCustodyNotice(new(ProtectionOrderCustodyKind.Confined, _today.AddDays(-400), _today.AddDays(-399),
                    ProtectionOrderSource.OtherAgency, "Booked into the Texas Department of Criminal Justice."), _context, _today);
                return order;
            });

            await TryAsync(logger, "the victim's protective order with no period", async () =>
                await OrderAsync(TexasProtectionOrderTypes.VictimProtectiveOrder, ("Nguyen", "Daniel"), ("Brooks", "Hannah"),
                    "Other", _today.AddDays(-30), new ProtectionOrderExpiry(ProtectionOrderExpiryKind.NotStated),
                    ProtectionOrderSource.CourtOrClerk, "199th District Court", withStayAway: false));
        }

        private async Task TryAsync(ILogger logger, string what, Func<Task<ProtectionOrder>> build)
        {
            try
            {
                db.ProtectionOrders.Add(await build());
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                db.ChangeTracker.Clear();
                logger.LogWarning(ex, "Demo dataset: could not add {Order}.", what);
            }
        }

        private async Task<ProtectionOrder> OrderAsync(
            string typeValue, (string Last, string First) restrained, (string Last, string First) protectedPerson,
            string relationship, DateOnly issuedOn, ProtectionOrderExpiry expiry, ProtectionOrderSource from, string court,
            bool withStayAway)
        {
            var restrainedId = await NameAsync(restrained.Last, restrained.First)
                ?? throw new InvalidOperationException($"No seeded name {restrained.Last}, {restrained.First}.");
            var protectedId = await NameAsync(protectedPerson.Last, protectedPerson.First)
                ?? throw new InvalidOperationException($"No seeded name {protectedPerson.Last}, {protectedPerson.First}.");

            var conditions = new List<ProtectionOrderConditionInput>
            {
                new(await PicklistAsync(PicklistTypes.ProtectionOrderCondition, NcicProtectionOrderConditions.NoAbuseOrStalking)),
                new(await PicklistAsync(PicklistTypes.ProtectionOrderCondition, NcicProtectionOrderConditions.NoCommunication)),
                new(await PicklistAsync(PicklistTypes.ProtectionOrderCondition, NcicProtectionOrderConditions.NoFirearms)),
            };
            if (withStayAway)
                conditions.Add(new(await PicklistAsync(PicklistTypes.ProtectionOrderCondition, NcicProtectionOrderConditions.StayAway),
                    ConditionAppliesTo.RestrainedPerson, "Within 500 feet of the protected person's residence and workplace."));

            return new ProtectionOrderFactory().Create(jurisdictionId, agencyId, new ProtectionOrderDetails
            {
                TypeId = await PicklistAsync(PicklistTypes.ProtectionOrderType, typeValue),
                IssuingCourtName = court,
                IssuingState = "TX",
                CourtCaseNumber = $"PO-{issuedOn:yy}-{Random.Shared.Next(1000, 9999)}",
                IssuedOn = issuedOn,
                ReceivedOn = issuedOn,
                ReceivedFrom = from,
                Parties =
                [
                    new(null, ProtectionOrderPartyRole.Restrained, restrainedId),
                    new(null, ProtectionOrderPartyRole.Protected, protectedId, null,
                        await PicklistAsync(PicklistTypes.ProtectionOrderRelationship, relationship)),
                ],
                Conditions = conditions,
                Places = withStayAway
                    ? [new(null, ProtectionOrderPlaceKind.Residence, 500, DistanceUnit.Feet), new(null, ProtectionOrderPlaceKind.WorkplaceOrBusiness, 500, DistanceUnit.Feet)]
                    : [],
            }, expiry, _today, userId);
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
