using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>What the tests of a seal carried out share: who acts, an order to seal that is confirmed, and reads of what it wrote.</summary>
public abstract class CourtOrderSealHarness : CourtOrderRestoreHarness
{
    protected const RecordRestrictions Sealed = RecordRestrictions.Sealed;
    protected const RecordRestrictions None = RecordRestrictions.None;
    protected const string Fbi = "730114KB6";

    protected static readonly IReadOnlySet<string> NoCustodian = new HashSet<string>(Clerk.Except([Permissions.RestrictedSealed]));

    /// <summary>Whoever works the register and carries orders out, and holds every permission but the custodian's.</summary>
    protected void AsClerk()
    {
        ActAs(UserB, AgencyA);
        ActWith(NoCustodian);
    }

    protected void AsCustodian()
    {
        ActAs(UserA, AgencyA);
        ActWith(Clerk);
    }

    /// <summary>A final order to seal, confirmed, with a line for each record: sealed unless it says otherwise.</summary>
    protected async Task<Guid> SealingAsync(params (string Type, Guid Id, string Disposition)[] lines)
    {
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        foreach (var (type, id, disposition) in lines)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, disposition,
                Note: disposition == CourtOrders.Exempt ? "A record of the kind Family Code 58.252 exempts." : null, Instruction: "Adviser: as the order says."));
        await DecideEveryNameFieldAsync(orderId, clear: false);
        await ConfirmAsync(orderId);
        return orderId;
    }

    /// <summary>False in the tests of the look at the texts themselves, which answer for each text as they mean to.</summary>
    protected bool AnswersTexts { get; set; } = true;

    /// <summary>The scope confirmed, and of an order that seals the texts beside its records answered (<see cref="LeaveTextsAsync"/>).</summary>
    protected new async Task ConfirmAsync(Guid orderId)
    {
        await base.ConfirmAsync(orderId);
        if (AnswersTexts && (await OrderInDbAsync(orderId)).Effect == CourtOrders.Seal)
            await LeaveTextsAsync(orderId);
    }

    /// <summary>
    /// A custodian answers for every text beside the order's records that nobody has answered (B8), the same for all: each is left as it is. The order
    /// waits for that, so every test that carries one out goes through here; whoever is signed in stays signed in.
    /// </summary>
    protected async Task<int> LeaveTextsAsync(Guid orderId)
    {
        var acting = Acting;
        var other = acting.Permissions is { } held && !held.Contains(Permissions.RestrictedSealed);
        if (other)
            AsCustodian();
        var left = await LeaveEveryTextAsync(orderId);
        if (other)
        {
            ActAs(acting.UserId, acting.AgencyId);
            ActWith(acting.Permissions);
        }
        return left;
    }

    protected Task<Guid> SealingAsync(params (string Type, Guid Id)[] records) =>
        SealingAsync(records.Select(r => (r.Type, r.Id, CourtOrders.Seal)).ToArray());

    /// <summary>Decides every field of every name on every line that seals, one way.</summary>
    protected async Task DecideEveryNameFieldAsync(Guid orderId, bool clear)
    {
        foreach (var line in (await GetAsync(orderId)).ScopeLines.Where(l => l.Disposition == CourtOrders.Seal))
        {
            var read = (await Send(new GetCourtOrderNameFieldsQuery(orderId, line.Id)))!;
            if (read.Fields.Count > 0)
                await Send(new DecideCourtOrderNameFieldsCommand(orderId, Guid.Parse(read.Version), line.Id,
                    read.Fields.Select(f => new CourtOrderNameFieldInput(f.NameId, f.Field, f.Digest, clear)).ToList()));
        }
    }

    protected const string VacatedSeal = "Order of 3 December 2026 vacating the sealing order";

    /// <summary>An order to seal, carried out.</summary>
    protected async Task<Guid> SealedAsync(params (string Type, Guid Id)[] records)
    {
        var orderId = await SealingAsync(records);
        await CarryOutAsync(orderId);
        return orderId;
    }

    /// <summary>The custodian who is signed in asks for the lift, and a second one confirms it.</summary>
    protected async Task LiftSealAsync(Guid orderId)
    {
        await Send(new LiftCourtOrderCommand(orderId, null, VacatedSeal));
        await ConfirmLiftAsync(orderId);
    }

    /// <summary>A decision opens the scope again: every field decided again, to be emptied, and the scope confirmed.</summary>
    protected async Task ClearEveryNameFieldAsync(Guid orderId)
    {
        await Send(new ReopenCourtOrderScopeCommand(orderId, null));
        await DecideEveryNameFieldAsync(orderId, clear: true);
        await ConfirmAsync(orderId);
    }

    protected async Task<CourtOrder> OrderInDbAsync(Guid orderId)
    {
        await using var db = CreateDb();
        return await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == orderId);
    }

    protected async Task<List<CourtOrderJournalEntry>> JournalAsync()
    {
        await using var accounts = CreateAccountsDb();
        return await accounts.CourtOrderJournalEntries.AsNoTracking().OrderBy(e => e.WrittenAtUtc).ToListAsync();
    }

    protected async Task<Name> NameAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == nameId);
    }

    protected async Task SetNameFieldsAsync(Guid nameId, string? fbi, string? local = null, string? method = null)
    {
        await using var db = CreateDb();
        await db.Names.IgnoreQueryFilters().Where(n => n.Id == nameId).ExecuteUpdateAsync(s => s
            .SetProperty(n => n.FbiNumber, fbi).SetProperty(n => n.LocalNumber, local).SetProperty(n => n.ModusOperandi, method));
    }

    /// <summary>As somebody types it on the name's page: the save keeps what was there before (roadmap 1.29).</summary>
    protected async Task TypeAsync(Guid nameId, string field, params string?[] values)
    {
        foreach (var value in values)
        {
            await using var db = CreateDb();
            db.Entry(await db.Names.IgnoreQueryFilters().SingleAsync(n => n.Id == nameId)).Property(field).CurrentValue = value;
            await db.SaveChangesAsync();
        }
    }

    protected async Task<DomainException> RefusedWithAsync(string code, Guid orderId)
    {
        var refused = await RefusedAsync(orderId);
        Assert.Equal(code, refused.Code);
        return refused;
    }

    /// <summary>Every column of one row, as it is stored.</summary>
    protected async Task<string> RowAsync(string table, Guid id)
    {
        await using var db = CreateDb();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"SELECT * FROM \"{table}\" WHERE \"Id\" = @id";
        var parameter = command.CreateParameter();
        (parameter.ParameterName, parameter.Value) = ("@id", id);
        command.Parameters.Add(parameter);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => $"{reader.GetName(i)}={(reader.IsDBNull(i) ? "null" : reader.GetValue(i))}"));
    }

    /// <summary>A field contact with the person of <paramref name="nameId"/>.</summary>
    protected async Task<Guid> ContactAsync(Guid nameId)
    {
        var place = await CreateLocationAsync("Main " + Guid.NewGuid().ToString("N")[..6]);
        await using var db = CreateDb();
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, place, UserA, TestFieldContacts.Named(await NameAsync(nameId), UserA));
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        return contact.Id;
    }
}
