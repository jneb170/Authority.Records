using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Warrants;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// An order to seal in the register, up to its carrying out (roadmap 1.20 PR 7b; decisions D8, D18, D21, D25 and amendments B1, B2, B4, B5, B10 and B15 of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): who confirms it, what of a sealed record anybody else is told, where each candidate starts and what
/// closes with a report.
/// </summary>
public sealed class CourtOrderSealRegisterTests : MasterIndexHarness
{
    private const string SubjectName = "Marlowe Quillfeather";
    private const string Instruction = "The agency's legal adviser: seal it.";
    private static readonly DateTime JuvenileBirth = DateTime.UtcNow.Date.AddYears(-15);

    private static readonly IReadOnlySet<string> Everything = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> Clerk = Everything.Except([Permissions.RestrictedSealed]).ToHashSet();
    private static readonly Guid Second = Guid.NewGuid();

    private readonly TestCustodyKeys _custodyKeys = new();

    public CourtOrderSealRegisterTests() => AsClerk();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton(_custodyKeys.Ring);

    public override void Dispose()
    {
        base.Dispose();
        _custodyKeys.Dispose();
    }

    /// <summary>Works the register and opens every record but a sealed one.</summary>
    private void AsClerk(Guid? user = null)
    {
        ActAs(user ?? UserA, AgencyA);
        ActWith(Clerk);
    }

    private void AsCustodian(Guid? user = null)
    {
        ActAs(user ?? Second, AgencyA);
        ActWith(Everything);
    }

    // A day back: the agency (US Central) is still on the previous date for six hours after UTC midnight.
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
    private static DateTime DaysAgo(int days) => DateTime.UtcNow.Date.AddDays(-days).AddHours(10);

    private async Task<Guid> LogAsync(string kind = CourtOrderKinds.TexasJuvenileSealing, string subject = SubjectName, DateTime? birth = null) =>
        (await Send(new LogCourtOrderCommand(
            kind, "County Court at Law No. 9", "JV-2026-0041", "Example", null, null, subject, DateOnly.FromDateTime(birth ?? JuvenileBirth), null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property", new DateOnly(2025, 3, 9), null, null, null, null)]))).Id;

    private async Task<CourtOrderDto> OrderAsync(Guid id) => (await Send(new GetCourtOrderQuery(id)))!;
    private async Task<CourtOrderCandidatesDto> CandidatesAsync(Guid id) => (await Send(new GetCourtOrderCandidatesQuery(id)))!;
    private Task AddAsync(Guid order, string type, Guid record, string disposition = CourtOrders.Seal, string? note = null, string? instruction = null) =>
        Send(new AddCourtOrderScopeLineCommand(order, null, type, record, disposition, Note: note, Instruction: instruction));
    private Task SetAsideAsync(Guid order, string type, Guid record) =>
        Send(new SetAsideCourtOrderCandidatesCommand(order, null, [new(type, record)], CourtOrders.DifferentPerson));
    private Task DeclareAsync(Guid order) => Send(new DeclareCourtOrderScopeCompleteCommand(order, null));
    private async Task ConfirmAsync(Guid order) => await Send(new ConfirmCourtOrderScopeCommand(order, Guid.Parse((await OrderAsync(order)).ScopeVersion)));
    private async Task ConfirmCloseAsync(Guid order, string outcome) =>
        await Send(new ConfirmCourtOrderCloseCommand(order, outcome, Guid.Parse((await OrderAsync(order)).Version)));

    private async Task CorrectSubjectAsync(Guid order, string subject, DateTime birth)
    {
        var read = await OrderAsync(order);
        await Send(new UpdateCourtOrderCommand(order, null, read.Court, read.CauseNumber, read.County, read.SignedOn, read.FinalOn, subject,
            DateOnly.FromDateTime(birth), read.Authority, read.ReturnOnly));
    }

    private static async Task<DomainException> RefusedAsync(string code, Func<Task> act)
    {
        var refused = await Assert.ThrowsAsync<DomainException>(act);
        Assert.Equal(code, refused.Code);
        return refused;
    }

    private async Task<Guid> ArrestOfAsync(Guid nameId, DateTime arrestedAt, Guid? incidentId = null)
    {
        long[] incidents = [];
        if (incidentId is { } id)
        {
            await using var db = CreateDb();
            incidents = [await db.Incidents.Where(i => i.Id == id).Select(i => i.RecordNumber).SingleAsync()];
        }
        await Send(new CreateArrestCommand(nameId, arrestedAt, incidents, $"AR-{Guid.NewGuid():N}"[..14]));
        await using var read = CreateDb();
        return await read.Arrests.Where(a => a.NameId == nameId && a.ArrestedAt == arrestedAt).Select(a => a.Id).SingleAsync();
    }

    private async Task InvolveAsync(Guid incidentId, Guid nameId, string role) =>
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, role)));

    /// <summary>The mark alone, as a court order carried out before would have left it: carrying one out is a later slice.</summary>
    private Task SealAsync(string type, params Guid[] records) => SealInAsync(AgencyA, type, records);

    private async Task SealInAsync(Guid agency, string type, params Guid[] records)
    {
        await using var db = CreateDb();
        foreach (var record in records)
        {
            var row = await db.Set<RestrictedRecord>().FirstOrDefaultAsync(r => r.RecordId == record);
            if (row is not null)
                db.Remove(row);
            await db.SaveChangesAsync();
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(record, JurisdictionId, agency, type, RecordRestrictions.Sealed, DateTime.UtcNow));
        }
        await db.SaveChangesAsync();
    }

    private async Task MarkCarriedOutAsync(Guid order, string status = CourtOrders.CarriedOut)
    {
        await using var db = CreateDb();
        var now = DateTime.UtcNow;
        await db.CourtOrders.Where(o => o.Id == order).ExecuteUpdateAsync(s => s
            .SetProperty(o => o.CarriedOutAtUtc, now).SetProperty(o => o.Status, status));
    }

    private async Task<Guid> ContactAsync(FieldContactPersonInput person, Guid? incident = null)
    {
        var place = await CreateLocationAsync("Main " + Guid.NewGuid().ToString("N")[..6]);
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, place, UserA, person);
        if (incident is { } about)
        {
            var by = new UserModificationContext(UserA);
            contact.AcquireLock(by, TimeSpan.FromMinutes(10));
            contact.AddLink(InvolvementOwnerTypes.Incident, about, null, by);
        }
        await using var db = CreateDb();
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        return contact.Id;
    }

    private async Task<Name> NameRecordAsync(string last, string first, DateTime birth)
    {
        var id = await CreateNameAsync(last, first, birth);
        await using var db = CreateDb();
        return await db.Names.AsNoTracking().SingleAsync(n => n.Id == id);
    }

    [Fact]
    public async Task In_an_agency_with_a_custodian_of_records_only_a_custodian_confirms_a_scope()
    {
        var arrest = await ArrestOfAsync(await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth), DaysAgo(30));
        var order = await LogAsync();
        await AddAsync(order, CourtOrders.ArrestRecord, arrest);
        await DeclareAsync(order);
        Custodians.Count = 1;

        AsClerk(Second);
        var read = await OrderAsync(order);
        Assert.True(read.ConfirmedByCustodian);
        Assert.False(read.CanBeConfirmedByCaller);
        Assert.False(read.NeedsCustodian);
        await RefusedAsync(CourtOrders.CustodianCode, () => ConfirmAsync(order));

        AsCustodian();
        Assert.True((await OrderAsync(order)).CanBeConfirmedByCaller);
        await ConfirmAsync(order);
        Assert.Equal(CourtOrders.Confirmed, (await OrderAsync(order)).Status);
    }

    [Fact]
    public async Task An_agency_with_neither_a_custodian_nor_a_sealed_record_confirms_as_before_and_an_order_to_seal_waits_for_one()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var sealing = await LogAsync();
        var removing = await LogAsync(CourtOrderKinds.TexasExpunction, "Somebody Else", new DateTime(1960, 2, 2));
        await AddAsync(sealing, CourtOrders.ArrestRecord, arrest);
        await DeclareAsync(sealing);

        AsClerk(Second);
        var read = await OrderAsync(sealing);
        Assert.False(read.ConfirmedByCustodian);
        Assert.True(read.CanBeConfirmedByCaller);
        Assert.True(read.NeedsCustodian);
        await ConfirmAsync(sealing);

        // Confirmed, it still cannot be carried out by anybody. The other order waits for nobody.
        var queue = (await Send(new GetCourtOrdersQuery())).Items.ToDictionary(o => o.Id);
        Assert.True(queue[sealing].NeedsCustodian);
        Assert.False(queue[removing].NeedsCustodian);
        Custodians.Count = 1;
        Assert.False((await Send(new GetCourtOrdersQuery())).Items.Single(o => o.Id == sealing).NeedsCustodian);
    }

    [Fact]
    public async Task An_agency_that_holds_a_sealed_record_and_has_no_custodian_confirms_nothing_until_it_names_one()
    {
        var person = await CreateNameAsync("Marrowby", "Tess", new DateTime(1980, 4, 4));
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var elsewhere = await ArrestOfAsync(await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1)), DaysAgo(60));
        await SealAsync(RestrictableRecordTypes.Arrest, elsewhere);

        // An order to destroy records, and one that is waiting to be scoped: each says so from the day it was received.
        var order = await LogAsync(CourtOrderKinds.TexasExpunction, "Tess Marrowby", new DateTime(1980, 4, 4));
        Assert.True((await OrderAsync(order)).NeedsCustodian);
        Assert.True(Assert.Single((await Send(new GetCourtOrdersQuery())).Items).NeedsCustodian);
        await AddAsync(order, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove);
        await DeclareAsync(order);

        AsClerk(Second);
        Assert.False((await OrderAsync(order)).CanBeConfirmedByCaller);
        var refused = await RefusedAsync(CourtOrders.NoCustodianCode, () => ConfirmAsync(order));
        Assert.Equal(CourtOrderCustody.NobodyMessage, refused.Message);

        Custodians.Count = 1;
        await RefusedAsync(CourtOrders.CustodianCode, () => ConfirmAsync(order));
        AsCustodian();
        await ConfirmAsync(order);
        Assert.False((await OrderAsync(order)).NeedsCustodian);
    }

    [Fact]
    public async Task A_close_that_rests_on_the_search_is_a_custodians_to_confirm_and_a_withdrawal_is_not()
    {
        Custodians.Count = 1;
        // A sealed record of the subject: the clerk's search finds nothing, and the custodian's finds it.
        var arrest = await ArrestOfAsync(await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth), DaysAgo(30));
        await SealAsync(RestrictableRecordTypes.Arrest, arrest);
        var order = await LogAsync();
        Assert.Empty((await CandidatesAsync(order)).Candidates);
        await Send(new ProposeCourtOrderCloseCommand(order, null, CourtOrders.NoRecords, null));

        AsClerk(Second);
        Assert.False((await OrderAsync(order)).CloseCanBeConfirmedByCaller);
        var told = await RefusedAsync(CourtOrders.CustodianCode, () => ConfirmCloseAsync(order, CourtOrders.NoRecords));
        Assert.DoesNotContain("sealed", told.Message, StringComparison.OrdinalIgnoreCase);
        AsCustodian();
        Assert.False((await OrderAsync(order)).CloseCanBeConfirmedByCaller);
        await RefusedAsync("court-order.candidates-undecided", () => ConfirmCloseAsync(order, CourtOrders.NoRecords));
        await Send(new CancelCourtOrderCloseCommand(order, null));

        AsClerk();
        await Send(new ProposeCourtOrderCloseCommand(order, null, CourtOrders.Withdrawn, "The petitioner withdrew it."));
        AsClerk(Second);
        Assert.True((await OrderAsync(order)).CloseCanBeConfirmedByCaller);
        await ConfirmCloseAsync(order, CourtOrders.Withdrawn);
    }

    [Fact]
    public async Task A_sealed_record_is_a_custodians_candidate_and_counts_for_the_others_only_once_a_custodian_decided_on_it()
    {
        Custodians.Count = 1;
        var person = await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var open = await ArrestOfAsync(person, DaysAgo(20));
        await SealAsync(RestrictableRecordTypes.Arrest, arrest);
        var order = await LogAsync();

        var clerks = await CandidatesAsync(order);
        Assert.Equal(open, Assert.Single(clerks.Candidates).RecordId);
        Assert.Equal((1, 0), (clerks.UndecidedCount, clerks.HiddenCount));

        AsCustodian();
        var custodians = await CandidatesAsync(order);
        var shown = Assert.Single(custodians.Candidates, c => c.RecordId == arrest);
        Assert.True(shown.IsSealed);
        Assert.Equal(CourtOrders.Seal, shown.SuggestedDisposition);
        Assert.Equal(2, custodians.UndecidedCount);
        await AddAsync(order, CourtOrders.ArrestRecord, arrest);

        AsClerk();
        clerks = await CandidatesAsync(order);
        Assert.Equal(open, Assert.Single(clerks.Candidates).RecordId);
        Assert.Equal((1, 1, 0), (clerks.UndecidedCount, clerks.HiddenCount, clerks.HiddenUndecidedCount));
        Assert.False(Assert.Single((await OrderAsync(order)).ScopeLines).Readable);
    }

    [Fact]
    public async Task What_a_sealed_record_says_of_a_person_finds_them_for_a_custodian_alone()
    {
        Custodians.Count = 1;
        // The name the order states and the date of birth are on record only because the arrest since sealed gave them.
        var person = await CreateNameAsync("Ottoline", "Brack");
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var open = await ArrestOfAsync(person, DaysAgo(20));
        await Send(new SaveNameAliasCommand(person, null, null, "Quillfeather", "Marlowe", null, InvolvementOwnerTypes.Arrest, arrest));
        await Send(new SaveNameAdditionalDateOfBirthCommand(person, null, JuvenileBirth, InvolvementOwnerTypes.Arrest, arrest));
        var order = await LogAsync();
        Assert.Equal([arrest, open], (await CandidatesAsync(order)).Candidates.Select(c => c.RecordId).OrderBy(id => id == open));

        await SealAsync(RestrictableRecordTypes.Arrest, arrest);
        var clerks = await CandidatesAsync(order);
        Assert.Empty(clerks.Candidates);
        Assert.Empty(clerks.Persons);
        Assert.Equal((0, 0), (clerks.UndecidedCount, clerks.HiddenCount));

        AsCustodian();
        var custodians = await CandidatesAsync(order);
        Assert.Equal([arrest, open], custodians.Candidates.Select(c => c.RecordId).OrderBy(id => id == open));
        Assert.Contains(CourtOrders.MatchedName, custodians.Candidates.Single(c => c.RecordId == open).Reasons);
        await SetAsideAsync(order, CourtOrders.ArrestRecord, arrest);
        await SetAsideAsync(order, CourtOrders.ArrestRecord, open);

        // Decided, they are beside each other as they are beside any record the clerk cannot open: one counted, and the other linked to it.
        AsClerk();
        clerks = await CandidatesAsync(order);
        var beside = Assert.Single(clerks.Candidates);
        Assert.Equal((open, GetCourtOrderCandidatesHandler.SetAside), (beside.RecordId, beside.Decision));
        Assert.Equal([CourtOrders.MatchedLinked], beside.Reasons);
        Assert.Empty(beside.PersonNameIds);
        Assert.Empty(clerks.Persons);
        Assert.Equal((0, 1, 0), (clerks.UndecidedCount, clerks.HiddenCount, clerks.HiddenUndecidedCount));
    }

    [Fact]
    public async Task A_name_on_sealed_records_alone_is_no_match_for_a_clerk()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth);
        await SealAsync(RestrictableRecordTypes.Arrest, await ArrestOfAsync(person, DaysAgo(30)));
        // A stranger's report, with their arrest as a juvenile on the matter's day. Where nobody is matched to the order's person, anybody on it may be them.
        var stranger = await CreateNameAsync("Abernathy", "Ottoline", JuvenileBirth.AddYears(1));
        var report = await CreateIncidentAsync();
        await ArrestOfAsync(stranger, new DateTime(2025, 3, 9, 14, 0, 0), report);
        var order = await LogAsync(CourtOrderKinds.TexasExpunction);

        Assert.True((await CandidatesAsync(order)).Candidates.Single(c => c.RecordId == report).Juvenile);
        AsCustodian();
        Assert.False((await CandidatesAsync(order)).Candidates.Single(c => c.RecordId == report).Juvenile);
    }

    /// <summary>A warrant and a protection order show whom they name to their own readers. Left out of the search, they would tell that the person is on a sealed record.</summary>
    [Fact]
    public async Task A_paper_on_somebody_whose_only_other_record_is_sealed_is_found_as_it_was_before()
    {
        Custodians.Count = 1;
        var wanted = await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var warrant = await WarrantAsync(wanted);
        // Another name record of the same person: they are found by either.
        var restrained = await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var restraining = await ProtectionOrderAsync(restrained, await CreateNameAsync("Abernathy", "Ottoline", new DateTime(1971, 1, 1)));
        var arrests = new[] { await ArrestOfAsync(wanted, DaysAgo(30)), await ArrestOfAsync(restrained, DaysAgo(29)) };
        var order = await LogAsync();
        Assert.Equal(4, (await CandidatesAsync(order)).UndecidedCount);

        await SealAsync(RestrictableRecordTypes.Arrest, arrests);
        var clerks = await CandidatesAsync(order);
        Assert.Empty(clerks.Candidates);
        Assert.Equal(new[] { warrant, restraining }.Order(), clerks.OtherRecords.Select(o => o.RecordId).Order());
        Assert.Equal((2, 0), (clerks.UndecidedCount, clerks.HiddenCount));
        await RefusedAsync("court-order.candidates-undecided", () => Send(new ProposeCourtOrderCloseCommand(order, null, CourtOrders.NoRecords)));
    }

    /// <summary>The index is shared by the agencies of a jurisdiction; a custodian of records is one of their own agency's.</summary>
    [Fact]
    public async Task What_another_agencys_sealed_record_says_of_a_person_finds_them_for_no_custodian_here()
    {
        Custodians.Count = 1;
        var person = await CreateNameAsync("Ottoline", "Brack");
        var open = await ArrestOfAsync(person, DaysAgo(20));
        ActAs(UserB, AgencyB);
        var theirs = await ArrestOfAsync(person, DaysAgo(30));
        await Send(new SaveNameAliasCommand(person, null, null, "Quillfeather", "Marlowe", null, InvolvementOwnerTypes.Arrest, theirs));
        await Send(new SaveNameAdditionalDateOfBirthCommand(person, null, JuvenileBirth, InvolvementOwnerTypes.Arrest, theirs));
        AsCustodian();
        var order = await LogAsync();
        var found = Assert.Single((await CandidatesAsync(order)).Candidates);
        Assert.Equal((open, CourtOrders.Seal), (found.RecordId, found.SuggestedDisposition));

        await SealInAsync(AgencyB, RestrictableRecordTypes.Arrest, theirs);
        var custodians = await CandidatesAsync(order);
        Assert.Empty(custodians.Candidates);
        Assert.Empty(custodians.Persons!);
        Assert.Equal((0, 0), (custodians.UndecidedCount, custodians.HiddenCount));
    }

    [Fact]
    public async Task A_date_of_birth_that_a_sealed_record_gave_makes_a_juvenile_for_a_custodian_alone()
    {
        Custodians.Count = 1;
        var person = await CreateNameAsync("Quillfeather", "Marlowe");
        var open = await ArrestOfAsync(person, DaysAgo(20));
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        await Send(new SaveNameAdditionalDateOfBirthCommand(person, null, JuvenileBirth, InvolvementOwnerTypes.Arrest, arrest));
        await SealAsync(RestrictableRecordTypes.Arrest, arrest);
        var sealing = await LogAsync();
        var expunction = await LogAsync(CourtOrderKinds.TexasExpunction);

        async Task<CourtOrderCandidateDto> OpenOneAsync(Guid order) => (await CandidatesAsync(order)).Candidates.Single(c => c.RecordId == open);
        Assert.Equal((null, CourtOrderSealing.NotJuvenileNote), ((await OpenOneAsync(sealing)).SuggestedDisposition, (await OpenOneAsync(sealing)).SuggestionNote));
        Assert.False((await OpenOneAsync(expunction)).Juvenile);

        AsCustodian();
        Assert.Equal(CourtOrders.Seal, (await OpenOneAsync(sealing)).SuggestedDisposition);
        Assert.True((await OpenOneAsync(expunction)).Juvenile);
    }

    [Fact]
    public async Task An_open_record_that_a_sealed_one_nobody_decided_on_leads_to_is_not_told_beside_another()
    {
        Custodians.Count = 1;
        // The order's name is this person's only by an alias their sealed arrest gave.
        var person = await CreateNameAsync("Ottoline", "Brack");
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var open = await ArrestOfAsync(person, DaysAgo(20));
        await Send(new SaveNameAliasCommand(person, null, null, "Quillfeather", "Marlowe", null, InvolvementOwnerTypes.Arrest, arrest));
        // A stranger's arrest on the matter's day, sealed too.
        var strangers = await ArrestOfAsync(await CreateNameAsync("Abernathy", "Tess", new DateTime(1980, 4, 4)), new DateTime(2025, 3, 9, 14, 0, 0));
        await SealAsync(RestrictableRecordTypes.Arrest, arrest, strangers);
        var order = await LogAsync();
        AsCustodian();
        await SetAsideAsync(order, CourtOrders.ArrestRecord, strangers);
        await SetAsideAsync(order, CourtOrders.ArrestRecord, open);

        AsClerk();
        var clerks = await CandidatesAsync(order);
        Assert.Empty(clerks.Candidates);
        Assert.Equal((0, 1, 0), (clerks.UndecidedCount, clerks.HiddenCount, clerks.HiddenUndecidedCount));

        // Once the arrest that ties the two is decided as well, the open one is beside it.
        AsCustodian();
        await SetAsideAsync(order, CourtOrders.ArrestRecord, arrest);
        AsClerk();
        clerks = await CandidatesAsync(order);
        Assert.Equal((open, 2), (Assert.Single(clerks.Candidates).RecordId, clerks.HiddenCount));
    }

    [Theory]
    [InlineData(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Seal)]
    [InlineData(CourtOrderKinds.TexasExpunction, CourtOrders.Remove)]
    public async Task A_clerk_declares_again_a_scope_a_custodian_put_sealed_records_on_and_the_custodian_confirms_it(string kind, string disposition)
    {
        Custodians.Count = 1;
        // The person is on sealed records alone, so the clerk's search knows nobody to compare whoever is on those records with.
        var birth = kind == CourtOrderKinds.TexasExpunction ? new DateTime(1971, 1, 1) : JuvenileBirth;
        var person = await CreateNameAsync("Quillfeather", "Marlowe", birth);
        var report = await CreateIncidentAsync();
        await InvolveAsync(report, person, "Suspect");
        var arrest = await ArrestOfAsync(person, DaysAgo(30), report);
        await SealAsync(RestrictableRecordTypes.Incident, report);
        await SealAsync(RestrictableRecordTypes.Arrest, arrest);
        var order = await LogAsync(kind, birth: birth);
        AsCustodian();
        await AddAsync(order, CourtOrders.IncidentRecord, report, disposition);
        await AddAsync(order, CourtOrders.ArrestRecord, arrest, disposition);

        AsClerk();
        await DeclareAsync(order);
        AsCustodian();
        Assert.True((await OrderAsync(order)).CanBeConfirmedByCaller);
        await Send(new ReopenCourtOrderScopeCommand(order, null));

        // The order turns out to be of somebody else: both lines now need the adviser's instruction, and the clerk is told so as of any record closed to them.
        AsClerk();
        await CorrectSubjectAsync(order, "Tess Marrowby", new DateTime(1980, 4, 4));
        await RefusedAsync("court-order.instruction", () => DeclareAsync(order));
        await CorrectSubjectAsync(order, SubjectName, birth);
        await DeclareAsync(order);
        AsCustodian();
        await ConfirmAsync(order);
    }

    [Fact]
    public async Task An_order_to_seal_starts_from_the_juveniles_own_arrests_and_reports_and_says_why_nothing_else_does()
    {
        var name = await NameRecordAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var report = await CreateIncidentAsync();
        await InvolveAsync(report, name.Id, "Suspect");
        var caseId = await Send(new OpenCaseCommand(report));
        var arrest = await ArrestOfAsync(name.Id, DaysAgo(30), report);
        var witnessed = await CreateIncidentAsync();
        await InvolveAsync(witnessed, name.Id, "Witness");
        var witnessedCase = await Send(new OpenCaseCommand(witnessed));
        var contact = await ContactAsync(TestFieldContacts.Named(name, UserA), report);
        var unlinked = await ContactAsync(TestFieldContacts.Named(name, UserA));

        var order = await LogAsync();
        var found = await CandidatesAsync(order);
        (string?, string?) At(Guid id)
        {
            var c = Assert.Single(found.Candidates, x => x.RecordId == id);
            return (c.SuggestedDisposition, c.SuggestionNote);
        }
        foreach (var seals in new[] { arrest, report, caseId, contact })
            Assert.Equal((CourtOrders.Seal, null), At(seals));
        Assert.Equal((null, CourtOrderSealing.ReportNote), At(witnessed));
        Assert.Equal((null, CourtOrderSealing.CaseNote), At(witnessedCase));
        Assert.Equal((null, CourtOrderSealing.ContactNote), At(unlinked));
        Assert.Equal([CourtOrders.Seal, CourtOrders.Exempt], Assert.Single(found.Candidates, c => c.RecordId == contact).AllowedDispositions);
        Assert.Empty(found.OtherRecords);
        Assert.Contains("58.259(a)(3)", found.ReachesPersonNote, StringComparison.Ordinal);
        Assert.Contains("58.252", (await OrderAsync(order)).ExemptHelp, StringComparison.Ordinal);

        // Somebody the state calls an adult: an arrest starts from nothing.
        var adult = await ArrestOfAsync(await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1)), DaysAgo(60));
        found = await CandidatesAsync(await LogAsync(subject: "Brack Ottoline", birth: new DateTime(1971, 1, 1)));
        Assert.Equal((null, CourtOrderSealing.NotJuvenileNote), At(adult));
    }

    [Fact]
    public async Task A_field_contact_is_sealed_by_a_line_and_by_no_other_kind_of_order()
    {
        var name = await NameRecordAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var contact = await ContactAsync(TestFieldContacts.Named(name, UserA));
        var order = await LogAsync();
        await RefusedAsync("court-order.set-aside", () => Send(new SetAsideCourtOrderCandidatesCommand(
            order, null, [new(CourtOrders.FieldContactRecord, contact)], CourtOrders.HandledByHand, "By the records supervisor.")));
        await AddAsync(order, CourtOrders.FieldContactRecord, contact);
        await DeclareAsync(order);
        var line = Assert.Single((await OrderAsync(order)).ScopeLines);
        Assert.Equal((CourtOrders.FieldContactRecord, CourtOrders.Seal), (line.RecordType, line.Disposition));

        // Whoever may not read field contacts is not shown the line, and does not confirm the scope.
        ActAs(Second, AgencyA);
        ActWith(Clerk.Except([Permissions.FieldContactRead]).ToHashSet());
        var read = await OrderAsync(order);
        Assert.False(Assert.Single(read.ScopeLines).Readable);
        Assert.False(read.CanBeConfirmedByCaller);
        await RefusedAsync("court-order.scope.unreadable", () => ConfirmAsync(order));

        AsClerk();
        var removing = await LogAsync(CourtOrderKinds.TexasExpunction);
        Assert.Equal(contact, Assert.Single((await CandidatesAsync(removing)).OtherRecords).RecordId);
        await Assert.ThrowsAsync<DomainException>(() => AddAsync(removing, CourtOrders.FieldContactRecord, contact, CourtOrders.Remove));
    }

    [Fact]
    public async Task Sealing_a_report_that_carries_somebody_elses_matter_needs_the_advisers_instruction_and_a_victim_is_none()
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var shared = await CreateIncidentAsync();
        await InvolveAsync(shared, name, "Suspect");
        await InvolveAsync(shared, await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1)), "Suspect");
        var own = await CreateIncidentAsync();
        await InvolveAsync(own, name, "Suspect");
        await InvolveAsync(own, await CreateNameAsync("Marrowby", "Tess", new DateTime(1980, 4, 4)), "Victim");
        var order = await LogAsync();

        var found = await CandidatesAsync(order);
        Assert.True(Assert.Single(found.Candidates, c => c.RecordId == shared).CarriesOthersMatter);
        Assert.False(Assert.Single(found.Candidates, c => c.RecordId == own).CarriesOthersMatter);
        Assert.Equal(CourtOrders.OthersMatterNote, found.OthersMatterNote);

        await AddAsync(order, CourtOrders.IncidentRecord, own);
        await RefusedAsync("court-order.instruction", () => AddAsync(order, CourtOrders.IncidentRecord, shared));
        await AddAsync(order, CourtOrders.IncidentRecord, shared, instruction: Instruction);
        await DeclareAsync(order);

        // Somebody else's arrest on the other report since: the line needs one now, and the scope is not confirmed without it.
        await ArrestOfAsync(await CreateNameAsync("Smithers", "Gale", new DateTime(1985, 3, 3)), DaysAgo(3), own);
        AsClerk(Second);
        Assert.False((await OrderAsync(order)).CanBeConfirmedByCaller);
        await RefusedAsync("court-order.instruction", () => ConfirmAsync(order));
    }

    [Fact]
    public async Task A_case_is_sealed_or_left_out_only_with_its_report()
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var report = await CreateIncidentAsync();
        await InvolveAsync(report, name, "Suspect");
        var caseId = await Send(new OpenCaseCommand(report));
        var order = await LogAsync();
        await RefusedAsync(CourtOrders.CaseAloneCode, () => AddAsync(order, CourtOrders.CaseRecord, caseId));
        await AddAsync(order, CourtOrders.IncidentRecord, report);
        await RefusedAsync(CourtOrders.CaseAloneCode, () => AddAsync(order, CourtOrders.CaseRecord, caseId, CourtOrders.Exempt, "Held by the juvenile board."));
        await AddAsync(order, CourtOrders.CaseRecord, caseId);
        await DeclareAsync(order);
    }

    [Theory]
    [InlineData(CourtOrders.CarriedOut)]
    [InlineData(CourtOrders.Verified)]
    public async Task An_order_to_seal_that_was_carried_out_is_the_custodians_alone(string status)
    {
        var arrest = await ArrestOfAsync(await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth), DaysAgo(30));
        var sealing = await LogAsync();
        await AddAsync(sealing, CourtOrders.ArrestRecord, arrest);
        // One that left every record out is the custodian's too: that it was carried out says whose records are sealed or not.
        var exempting = await LogAsync();
        await AddAsync(exempting, CourtOrders.ArrestRecord, arrest, CourtOrders.Exempt, "A record 58.252 names.");
        var removing = await LogAsync(CourtOrderKinds.TexasExpunction);
        await MarkCarriedOutAsync(sealing, status);
        await MarkCarriedOutAsync(exempting, status);
        await MarkCarriedOutAsync(removing);
        var statuses = new GetCourtOrdersQuery([CourtOrders.CarriedOut, CourtOrders.Verified]);

        Assert.Equal(removing, Assert.Single((await Send(statuses)).Items).Id);
        foreach (var order in new[] { sealing, exempting })
        {
            Assert.Null(await Send(new GetCourtOrderQuery(order)));
            Assert.Null(await Send(new GetCourtOrderCandidatesQuery(order)));
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Send(new HoldCourtOrderCommand(order, null, CourtOrders.HoldReasons[0], null)));
        }

        AsCustodian();
        Assert.Equal(3, (await Send(statuses)).TotalCount);
        Assert.NotNull(await Send(new GetCourtOrderQuery(sealing)));
    }

    [Fact]
    public async Task A_custodian_is_shown_what_closes_with_a_report_and_what_else_there_is_is_counted()
    {
        await Send(new Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems.SeedDefaultPicklistItemsCommand(PicklistTypes.ProsecutorOffice));
        var subject = await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var other = await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1));
        var report = await CreateIncidentAsync();
        await InvolveAsync(report, subject, "Suspect");
        await InvolveAsync(report, other, "Victim");
        var caseId = await Send(new OpenCaseCommand(report));
        var own = await ArrestOfAsync(subject, DaysAgo(30), report);
        var others = await ArrestOfAsync(other, DaysAgo(29), report);
        // An offender and a victim of the crime data, each linked to a name record that is not on the report as a person.
        var offender = await CreateNameAsync("Pemberton", "Vale", new DateTime(1985, 6, 6));
        await Send(new AcquireIncidentLockCommand(report));
        await Send(new SaveIncidentOffenderCommand(report, null, new IncidentOffenderDetails { NameId = offender }));
        var victim = await CreateNameAsync("Abernathy", "Lorne", new DateTime(1990, 7, 7));
        await Send(new SaveIncidentVictimCommand(report, null, new IncidentVictimDetails { VictimType = "I", NameId = victim }));
        var filing = await FilingAsync(caseId, other);
        var warrant = await WarrantAsync(other, report);
        var tag = await EvidenceAsync(report);

        // On another report, which the order leaves open, a filing against the subject that names no arrest.
        var staying = await CreateIncidentAsync();
        await InvolveAsync(staying, subject, "Suspect");
        var stayingCase = await Send(new OpenCaseCommand(staying));
        var stays = await FilingAsync(stayingCase, subject);

        var order = await LogAsync();
        await AddAsync(order, CourtOrders.IncidentRecord, report, instruction: Instruction);
        await AddAsync(order, CourtOrders.ArrestRecord, own);

        // It is the custodian's: the clerk is refused whatever the order says.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetCourtOrderClosesWithQuery(order)));

        AsCustodian();
        var closes = (await Send(new GetCourtOrderClosesWithQuery(order)))!;
        var item = Assert.Single(closes.Reports);
        Assert.Equal(report, item.IncidentId);
        Assert.Equal([victim, other, offender], item.OtherPeople!.Select(p => p.NameId)); // by surname
        Assert.Equal((others, false), (Assert.Single(item.LoseTheirReport).RecordId, item.LoseTheirReport[0].IsSubjects));
        Assert.Equal((caseId, true), (item.Case!.CaseId, item.Case.IsOpen));
        Assert.Equal((filing, false), (Assert.Single(item.Case.Filings).FilingId, item.Case.Filings[0].IsSubjects));
        Assert.Equal((tag, true), (Assert.Single(item.Evidence).TagNumber, item.Evidence[0].IsInCustody));
        Assert.Equal(warrant, Assert.Single(item.Warrants).WarrantId);
        Assert.Equal((0, 0), (item.NotShown, item.OtherPeopleNotShown));
        Assert.Equal((stays, true), (Assert.Single(closes.FilingsThatStay).FilingId, closes.FilingsThatStay[0].IsSubjects));

        // What the custodian may not open is counted, and nobody is named without the name index.
        ActWith(Everything.Except([Permissions.WarrantRead, Permissions.EvidenceRead, Permissions.NameRead, Permissions.CaseRead]).ToHashSet());
        closes = (await Send(new GetCourtOrderClosesWithQuery(order)))!;
        item = Assert.Single(closes.Reports);
        Assert.Null(item.OtherPeople);
        Assert.Equal(3, item.OtherPeopleNotShown);
        Assert.Null(item.Case);
        Assert.Empty(item.Evidence);
        Assert.Empty(item.Warrants);
        Assert.Null(Assert.Single(item.LoseTheirReport).IsSubjects);
        Assert.Equal(3, item.NotShown); // the case, the item and the warrant
        Assert.Equal((0, 1), (closes.FilingsThatStay.Count, closes.FilingsThatStayNotShown));

        // Without the register it is an order that is not there.
        ActWith(Everything.Except([Permissions.CourtOrderRead]).ToHashSet());
        Assert.Null(await Send(new GetCourtOrderClosesWithQuery(order)));
    }

    /// <summary>
    /// The people on a report are named in two places, its people and its crime data, and a merge can leave a line on the retired name in either. Each person is one, and the
    /// order's subject is none of the others wherever they are named.
    /// </summary>
    [Fact]
    public async Task Each_person_closes_with_a_report_once_whatever_names_them_and_the_subject_never_does()
    {
        var subject = await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var subjectAsWell = await CreateNameAsync("Quillfeather", "Marlo", JuvenileBirth);
        var other = await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1));
        var otherAsWell = await CreateNameAsync("Ottolin", "Brack", new DateTime(1971, 1, 1));
        var report = await CreateIncidentAsync();
        foreach (var name in new[] { subject, subjectAsWell })
            await InvolveAsync(report, name, "Suspect");
        foreach (var name in new[] { other, otherAsWell })
            await InvolveAsync(report, name, "Victim");
        await Send(new AcquireIncidentLockCommand(report));
        foreach (var name in new[] { subject, subjectAsWell })
            await Send(new SaveIncidentOffenderCommand(report, null, new IncidentOffenderDetails { NameId = name }));
        foreach (var name in new[] { other, otherAsWell })
            await Send(new SaveIncidentVictimCommand(report, null, new IncidentVictimDetails { VictimType = "I", NameId = name }));
        await Send(new MergeNamesCommand(subject, subjectAsWell, [], "Same person"));
        await Send(new MergeNamesCommand(other, otherAsWell, [], "Same person"));
        await using (var db = CreateDb())
        {
            // What makes the test: each retired name is still on the report, as a person and in its crime data.
            var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == report);
            Assert.Equal(new Guid?[] { subject, subjectAsWell }.Order(), incident.Offenders.Select(o => o.NameId).Order());
            Assert.Equal(new Guid?[] { other, otherAsWell }.Order(), incident.Victims.Select(v => v.NameId).Order());
            Assert.Equal(4, await db.NameInvolvements.CountAsync(i => i.OwnerId == report && i.UnlinkedAtUtc == null));
        }

        var order = await LogAsync();
        AsCustodian();
        await AddAsync(order, CourtOrders.IncidentRecord, report);
        var item = Assert.Single((await Send(new GetCourtOrderClosesWithQuery(order)))!.Reports);
        Assert.Equal((other, 0), (Assert.Single(item.OtherPeople!).NameId, item.OtherPeopleNotShown));

        ActWith(Everything.Except([Permissions.NameRead]).ToHashSet());
        item = Assert.Single((await Send(new GetCourtOrderClosesWithQuery(order)))!.Reports);
        Assert.Null(item.OtherPeople);
        Assert.Equal(1, item.OtherPeopleNotShown);
    }

    /// <summary>1.3, D22 and 1.27: who is on a report is on what closes with it, so the trail says of the report what opening it says, and nothing of an order.</summary>
    /// <param name="byDuplicate">
    /// Whom the report shows beside the order's subject is a second name record of the victim, one nobody has merged into theirs, which the victim's own entry was taken off for.
    /// </param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_restricted_report_whose_people_were_shown_with_what_closes_is_in_the_trail_as_opened(bool byDuplicate)
    {
        var subject = await CreateNameAsync("Quillfeather", "Marlowe", JuvenileBirth);
        var victim = await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1));
        var report = await CreateIncidentAsync();
        await InvolveAsync(report, subject, "Suspect");
        var entry = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, report, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var pseudonym = await Send(new RecordVictimPseudonymCommand(entry, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        if (byDuplicate)
        {
            await using (var db = CreateDb())
                Assert.Equal(1, await db.NameInvolvements.Where(x => x.Id == entry).ExecuteUpdateAsync(s => s.SetProperty(x => x.UnlinkedAtUtc, DateTime.UtcNow)));
            victim = await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1));
            await InvolveAsync(report, victim, "Witness");
        }
        await SealAsync(RestrictableRecordTypes.Incident, report);
        var order = await LogAsync();
        AsCustodian();
        await AddAsync(order, CourtOrders.IncidentRecord, report);

        List<Guid> before;
        await using (var db = CreateDb())
            before = await db.AuditLogReadModels.IgnoreQueryFilters().Select(a => a.Id).ToListAsync();
        var closes = (await Send(new GetCourtOrderClosesWithQuery(order)))!;
        Assert.Equal(victim, Assert.Single(Assert.Single(closes.Reports).OtherPeople!).NameId);

        await using var read = CreateDb();
        var rows = await read.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Include(a => a.Subjects).Where(a => !before.Contains(a.Id)).ToListAsync();
        IEnumerable<Guid?> NamedOn(string request) =>
            Assert.Single(rows, r => r.EventType == request) is var row && row.Subjects.Count > 0 ? row.Subjects.Select(x => x.RecordId).Order() : [row.AggregateId];
        Assert.Equal([order], NamedOn(nameof(GetCourtOrderClosesWithQuery)));
        Assert.Equal([report], NamedOn("RestrictedRecordOpened"));
        Assert.Equal(new Guid?[] { report, pseudonym }.Order(), NamedOn(nameof(GetIncidentByIdQuery)));
        Assert.Equal(3, rows.Count);
        var ofTheReport = rows.Where(r => r.EventType != nameof(GetCourtOrderClosesWithQuery)).ToList();
        Assert.DoesNotContain(ofTheReport, r => (r.Message + r.Payload).Contains(order.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rows.Single(r => r.EventType == nameof(GetCourtOrderClosesWithQuery)).CorrelationId, ofTheReport.Select(r => r.CorrelationId));
    }

    private async Task<Guid> ProtectionOrderAsync(Guid restrained, Guid protectedPerson)
    {
        var options = await Send(new GetProtectionOrderOptionsQuery());
        var details = new ProtectionOrderDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasProtectionOrderTypes.EmergencyProtection).Id, IssuingCourtName = "Magistrate, Precinct 2",
            CourtCaseNumber = "MAG-2026-0100", IssuedOn = Today.AddDays(-2), ReceivedOn = Today, ReceivedFrom = ProtectionOrderSource.Magistrate,
            Parties = [new(null, ProtectionOrderPartyRole.Restrained, restrained), new(null, ProtectionOrderPartyRole.Protected, protectedPerson)],
            Conditions = [new(options.Conditions.Single(c => c.Value == NcicProtectionOrderConditions.StayAway).Id, ConditionAppliesTo.RestrainedPerson, "500 feet")],
            Places = [],
        };
        return (await Send(new CreateProtectionOrderCommand(details, new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(75))))).Id;
    }

    private async Task<Guid> FilingAsync(Guid caseId, Guid defendant)
    {
        Guid office, charge;
        await using (var db = CreateDb())
        {
            office = await db.PicklistItems.Where(p => p.PicklistType == PicklistTypes.ProsecutorOffice && p.Value == "DistrictAttorney").Select(p => p.Id).SingleAsync();
            var row = await db.Charges.FirstOrDefaultAsync(c => c.StatuteCitation == "30.02(c)(1)");
            if (row is null)
            {
                db.Charges.Add(row = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
                    OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990004"));
                await db.SaveChangesAsync();
            }
            charge = row.Id;
            (await db.Cases.SingleAsync(c => c.Id == caseId)).Assign(UserB, null, null, UserB, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        return await Send(new Modules.Records.Application.Cases.Commands.StartCaseFiling.StartCaseFilingCommand(
            caseId, defendant, null, office, CaseFilings.InCustody, [new(charge, 1)]));
    }

    private async Task<Guid> WarrantAsync(Guid subject, Guid? incidentId = null)
    {
        var options = await Send(new GetWarrantOptionsQuery());
        var created = await Send(new CreateWarrantCommand(new WarrantDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasWarrantTypes.CapiasProFine).Id, WarrantNumber = "MC-2026-07731", CourtCaseNumber = "C-118-2026",
            IssuingCourtName = "Example Municipal Court", IssuedOn = Today.AddDays(-10), ReceivedOn = Today.AddDays(-9), SubjectNameId = subject,
            SubjectNameAsOnWarrant = "OTTOLINE, BRACK", Level = WarrantLevel.Misdemeanor, Charges = [new(null, "Failure to appear", 1, "5015", "C-118-2026")],
            BondKind = WarrantBondKind.Amount, BondAmount = 425m, BondTypeId = options.BondTypes.Single(b => b.Value == "Cash").Id,
            Extradition = ExtraditionLimit.InStatePickupOnly, ExtraditionLimits = "Within the county only",
        }));
        await using var db = CreateDb();
        await db.Warrants.Where(w => w.Id == created.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.IncidentId, incidentId));
        return created.Id;
    }

    private async Task<string> EvidenceAsync(Guid incidentId)
    {
        const string tag = "E-26-0001";
        await using var db = CreateDb();
        var property = new PropertyItem(JurisdictionId, AgencyA, new PropertyItemDetails
        {
            PropertyDescriptionCode = "25", SerialNumberState = PropertySerialStates.None, Description = "Duffel bag",
        });
        var locker = EvidenceStorageLocation.Create(JurisdictionId, AgencyA, "DROP-1", "Drop locker", EvidenceLocationKind.Locker, true, null, 0, null);
        db.AddRange(property, locker);
        await db.SaveChangesAsync();
        var officer = new EvidencePerson(UserA, "Pat Example", "1201");
        var (item, submitted) = EvidenceItem.TakeIn(new EvidenceIntake(JurisdictionId, AgencyA, tag, property.Id, InvolvementOwnerTypes.Incident, incidentId, 1,
                ReportPropertySnapshot.Of(property, UserA),
                new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.Drugs, EvidenceRetentionClasses.Drugs, null, null),
                new EvidenceStateRules([], false, false), new EvidencePackage(1, "TaggedLooseItem", "S-1", null, 12.345m, "g"), null),
            EvidenceDropOff.IntoLocation(new EvidencePlace(locker.Id, "DROP Drop locker", true, true)), null, new EvidenceAct(officer, DateTime.UtcNow));
        db.EvidenceItems.Add(item);
        db.EvidenceCustodyEvents.Add(submitted);
        await db.SaveChangesAsync();
        return tag;
    }
}
