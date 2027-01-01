using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The details of an order that the check after a restored backup wrote again, typed in from the court's paper once (roadmap 1.20 PR 10e), and what the queue says of an order
/// that waits for somebody to do so.
/// </summary>
public sealed class CourtOrderDetailsAgainTests : CourtOrderPersonForgottenHarness
{
    private const string NotEntered = "The details were not entered. Check the name and the date of birth against the paper and the person's own record.";
    private const string NotThisOrder = "The details of this order cannot be entered here. That is for an order that was written again after a restored backup, and is done once.";

    /// <summary>A backup from before the order was logged, put back once it was carried out: the check writes the order again with its records alone.</summary>
    private async Task<Guid> WrittenAgainAsync(Func<Task<Guid>> confirmed)
    {
        BackUp();
        var orderId = await confirmed();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.True((await OrderInDbAsync(orderId)).LacksDetails);
        return orderId;
    }

    private Task<Guid> WrittenAgainAsync(string effect, SharedReport r, params (string Type, Guid Id)[] records) => WrittenAgainAsync(() =>
        effect == CourtOrders.Seal ? SealingForAsync(SubjectName, Born, records) : NondisclosureAsync(r.PersonId, records));

    private async Task<EnterCourtOrderDetailsCommand> DetailsAsync(Guid orderId, string subject = SubjectName, DateOnly? born = null, Guid? version = null) => new(
        orderId, version ?? Guid.Parse((await GetAsync(orderId)).Version), Court, CauseNumber, "Example", Today.AddDays(-40), Today.AddDays(-5), subject, born,
        Today.AddDays(-3), CourtOrders.FromCourt, CourtOrders.SecureEmail);

    private async Task EnterAsync(Guid orderId, string subject = SubjectName, DateOnly? born = null) => await Send(await DetailsAsync(orderId, subject, born));

    private async Task RefusedAsync(string message, Guid orderId, string subject = SubjectName, DateOnly? born = null)
    {
        var version = (await GetAsync(orderId)).Version;
        var refused = await Assert.ThrowsAsync<DomainException>(() => EnterAsync(orderId, subject, born));
        Assert.Equal((CourtOrders.DetailsCode, message), (refused.Code, refused.Message));
        Assert.Equal(version, (await GetAsync(orderId)).Version);
    }

    private async Task<CourtOrderListItemDto?> QueuedAsync(Guid orderId) => (await Send(new GetCourtOrdersQuery())).Items.SingleOrDefault(o => o.Id == orderId);

    /// <summary>What the queue says that the order waits for: its details, and a person to check.</summary>
    private async Task<(bool Details, bool Person)> AskedAsync(Guid orderId)
    {
        var row = await QueuedAsync(orderId) ?? throw new InvalidOperationException("The order is not in the queue.");
        return (row.DetailsToEnter, row.PersonToCheck);
    }

    private async Task MarkAsync(Guid arrestId) => await Send(
        new RestrictRecordCommand(CourtOrders.ArrestRecord, arrestId, nameof(RecordRestrictions.Sensitive), "An informant."));

    [Theory]
    [InlineData(CourtOrders.Restrict)]
    [InlineData(CourtOrders.Seal)]
    public async Task The_details_of_an_order_written_again_are_typed_in_once_and_the_queue_asks_for_them_until_then(string effect)
    {
        var r = await SharedReportAsync();
        var orderId = await WrittenAgainAsync(effect, r, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        var queued = await QueuedAsync(orderId);
        Assert.Equal((CourtOrders.CarriedOut, true, false), (queued!.Status, queued.DetailsToEnter, queued.PersonToCheck));
        var page = await GetAsync(orderId);
        Assert.Equal((true, string.Empty, (string?)null, (DateOnly?)null), (page.DetailsToEnter, page.SubjectName, page.Court, page.ReceivedOn));

        await EnterAsync(orderId, born: Born);

        page = await GetAsync(orderId);
        Assert.Equal((false, SubjectName, (DateOnly?)Born, Court, CauseNumber, "Example"),
            (page.DetailsToEnter, page.SubjectName, page.SubjectDateOfBirth, page.Court, page.CauseNumber, page.County));
        Assert.Equal((Today.AddDays(-40), Today.AddDays(-5), Today.AddDays(-3), CourtOrders.FromCourt, CourtOrders.SecureEmail),
            (page.SignedOn, page.FinalOn, page.ReceivedOn, page.ReceivedFrom, page.ReceivedBy));
        queued = await QueuedAsync(orderId);
        Assert.Equal((page.DueOn, false, false), (queued!.DueOn, queued.DetailsToEnter, queued.PersonToCheck));
        Assert.NotNull(page.DueOn);
        var order = await OrderInDbAsync(orderId);
        Assert.Equal((false, null), (order.LacksDetails, order.PersonJournalEntryId));
        Assert.All(order.ScopeLines, l => Assert.Null(l.PersonGone));
        await RefusedAsync(NotThisOrder, orderId, born: Born);

        // The trail has that they were entered and by whom, and no word of the paper (D25).
        var trail = string.Join('\n', await TrailOfAsync(orderId));
        Assert.Contains("details entered after a restored backup", trail, StringComparison.Ordinal);
        Assert.All(Typed.Except(["TX-EXPUNCTION"]), t => Assert.DoesNotContain(t, trail, StringComparison.OrdinalIgnoreCase));
        IdentifierLeakAssert.NotInText(trail, CauseNumber);

        // It is an order as any other now: it owes its letters, and ends.
        await EndAsync(orderId);
        Assert.Equal(CourtOrders.Verified, (await OrderInDbAsync(orderId)).Status);
    }

    /// <summary>A backup from before the details were entered loses them, and they are asked for again.</summary>
    [Fact]
    public async Task Details_that_another_backup_lost_are_asked_for_again()
    {
        var r = await SharedReportAsync();
        var orderId = await WrittenAgainAsync(CourtOrders.Seal, r, (CourtOrders.IncidentRecord, r.IncidentId));
        BackUp();
        await EnterAsync(orderId, born: Born);

        await RestoreAsync();
        Assert.False((await CheckAsync()).NeedsAttention);

        Assert.True((await QueuedAsync(orderId))!.DetailsToEnter);
        await EnterAsync(orderId, born: Born);
        Assert.Equal(SubjectName, (await GetAsync(orderId)).SubjectName);
    }

    /// <summary>Every other order that names nobody, or does, has an answer of its own, which the right name does not change: what was forgotten is not typed back.</summary>
    [Theory]
    [InlineData("ordinary")]
    [InlineData("open")]
    [InlineData("forgotten")]
    [InlineData("reduced")]
    [InlineData("lifted")]
    public async Task No_other_order_takes_details(string which)
    {
        var r = await SharedReportAsync();
        var records = (CourtOrders.IncidentRecord, r.IncidentId);
        var orderId = which switch
        {
            "open" => await SealingForAsync(SubjectName, Born, records),
            "reduced" => await TakenOutAsync(r),
            "lifted" => await WrittenAgainAsync(CourtOrders.Restrict, r, records),
            _ => await EarlierAsync(CourtOrders.Seal, r, records),
        };
        if (which == "forgotten")
        {
            await TakenOutAsync(r);
            await AssertForgottenAsync(orderId, r.IncidentId);
        }
        else if (which == "reduced")
            await EndAsync(orderId);
        else if (which == "lifted")
            await LiftAsync(orderId);

        Assert.False((await GetAsync(orderId)).DetailsToEnter);
        Assert.NotEqual(true, (await QueuedAsync(orderId))?.DetailsToEnter);
        foreach (var name in new[] { SubjectName, "Linus Harrowgate" })
            if (which == "reduced")
                Assert.Equal(CourtOrders.ReducedCode, (await Assert.ThrowsAsync<DomainException>(() => EnterAsync(orderId, name, Born))).Code);
            else
                await RefusedAsync(NotThisOrder, orderId, name, Born);
        Assert.Equal(which is "ordinary" or "open" ? SubjectName : "", (await OrderInDbAsync(orderId)).SubjectName);
    }

    /// <summary>
    /// With a line kept from them somebody could type names until one is taken, and learn who is on that record. So the order is not there for them, as one that is not there
    /// at all, whichever name they type; and neither the queue nor the page says that something is asked.
    /// </summary>
    [Theory]
    [InlineData(Permissions.RecordsPseudonym)]
    [InlineData(Permissions.NameRead)]
    [InlineData(Permissions.IncidentRead)]
    [InlineData(Permissions.RestrictedNondisclosure)]
    public async Task Whoever_is_kept_from_a_line_has_one_answer_for_every_name_and_is_not_asked(string missing)
    {
        var r = await SharedReportAsync();
        if (missing == Permissions.RestrictedNondisclosure)
            await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly));
        var orderId = await WrittenAgainAsync(CourtOrders.Restrict, r, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        // Closed without its details it is in the list for them alone.
        await EndAsync(orderId);
        var asked = (await Send(new GetCourtOrdersQuery())).TotalCount;

        ActWith(Clerk.Except([missing]).ToHashSet());

        Assert.False((await GetAsync(orderId)).DetailsToEnter);
        Assert.Equal((asked - 1, (CourtOrderListItemDto?)null), ((await Send(new GetCourtOrdersQuery())).TotalCount, await QueuedAsync(orderId)));
        Assert.All((await Send(new GetCourtOrdersQuery([CourtOrders.Verified]))).Items, o => Assert.False(o.DetailsToEnter));
        var none = Guid.NewGuid();
        foreach (var (id, name) in new[] { (orderId, SubjectName), (orderId, "Linus Harrowgate"), (Guid.NewGuid(), SubjectName) })
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(await DetailsAsync(id, name, Born, version: none)));
            Assert.Equal("Court order record not found.", refused.Message);
        }
        ActWith(Clerk);
        Assert.True((await QueuedAsync(orderId))!.DetailsToEnter);
    }

    [Fact]
    public async Task It_takes_the_permission_that_carries_orders_out_the_order_as_it_was_shown_and_nothing_else_at_work()
    {
        var r = await SharedReportAsync();
        var orderId = await WrittenAgainAsync(CourtOrders.Restrict, r, (CourtOrders.IncidentRecord, r.IncidentId));
        await Assert.ThrowsAsync<RecordVersionConflictException>(async () => await Send(await DetailsAsync(orderId, version: Guid.NewGuid())));
        using (CourtOrderRepeat.TryHoldRebuilds(JurisdictionId))
            Assert.Equal("court-order.busy", (await Assert.ThrowsAsync<DomainException>(() => EnterAsync(orderId))).Code);
        ActWith(Clerk.Except([Permissions.CourtOrderCarryOut]).ToHashSet());
        Assert.False((await GetAsync(orderId)).DetailsToEnter);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => EnterAsync(orderId));
        Assert.True((await OrderInDbAsync(orderId)).LacksDetails);
    }

    /// <summary>The name has to be that of somebody on the records, as their own record has it: who is only alike is not taken, and the refusal is one.</summary>
    [Theory]
    [InlineData(CourtOrders.Seal, "QUILLFEATHER, MARLOWE", null, true)]
    [InlineData(CourtOrders.Seal, "Marlowe Quillfeather", "1990-04-12", true)]
    [InlineData(CourtOrders.Seal, "Mo Wexcombe", null, true)] // an alias of theirs
    [InlineData(CourtOrders.Seal, "Orson Vexley", "1979-09-01", true)] // also arrested on the report
    [InlineData(CourtOrders.Seal, "Marlowe Quillfeather", "1990-04-13", false)]
    [InlineData(CourtOrders.Seal, "Marlow Quillfeather", null, false)]
    [InlineData(CourtOrders.Seal, "Quillfeather", null, false)]
    [InlineData(CourtOrders.Seal, "Linus Harrowgate", null, false)]
    // The line of an order of nondisclosure says whom it protects.
    [InlineData(CourtOrders.Restrict, "Marlowe Quillfeather", null, true)]
    [InlineData(CourtOrders.Restrict, "Orson Vexley", "1979-09-01", false)]
    public async Task The_name_is_that_of_somebody_on_the_records(string effect, string subject, string? born, bool taken)
    {
        var r = await SharedReportAsync();
        var orderId = await WrittenAgainAsync(effect, r, (CourtOrders.IncidentRecord, r.IncidentId));
        var birth = born is null ? (DateOnly?)null : DateOnly.ParseExact(born, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (taken)
        {
            await EnterAsync(orderId, subject, birth);
            Assert.Equal(subject, (await GetAsync(orderId)).SubjectName);
            return;
        }
        await RefusedAsync(NotEntered, orderId, subject, birth);
        Assert.True((await OrderInDbAsync(orderId)).LacksDetails);
        Assert.True((await QueuedAsync(orderId))!.DetailsToEnter);
    }

    /// <summary>
    /// A later order took the person out of the report while this one named nobody, so nothing on it can say that it was them. Their name is not typed back, and the answer is that
    /// of any name: not where the agency left them on the report as a witness either, nor one that could be theirs for want of a date of birth. The queue asks about the report.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whom_a_later_order_took_out_of_the_records_is_not_named_again(bool staysAsWitness)
    {
        var r = await SharedReportAsync();
        var orderId = await WrittenAgainAsync(CourtOrders.Seal, r, (CourtOrders.IncidentRecord, r.IncidentId));
        if (staysAsWitness)
            await CarryOutAsync(await OrderedAsync(r, r.Suspect));
        else
            await TakenOutAsync(r);
        var order = await OrderInDbAsync(orderId);
        Assert.Equal((true, true), (order.LacksDetails, Assert.Single(order.ScopeLines).IsPersonInDoubt));
        Assert.Equal((true, true), await AskedAsync(orderId));

        await RefusedAsync(NotEntered, orderId, born: Born);
        await RefusedAsync(NotEntered, orderId);
        await RefusedAsync(NotEntered, orderId, "Linus Harrowgate");
        await RefusedAsync(NotEntered, orderId, Other);
        // Somebody else who is still on the report as an offender, and of whom a date of birth tells that they are not the one.
        await EnterAsync(orderId, Other, OtherBorn);
        Assert.Equal(Other, (await GetAsync(orderId)).SubjectName);
        Assert.Equal((false, true), await AskedAsync(orderId));
        await AnswerAsync(orderId, stillOnRecord: true);
        Assert.Equal((false, false), await AskedAsync(orderId));
    }

    /// <summary>
    /// The same after another restore, of a backup from before both orders. The later one is not in the register then: it cannot be entered on the report again either, on which
    /// the person is a witness alone. The journal has that this order's line was in doubt.
    /// </summary>
    [Fact]
    public async Task Another_restore_that_loses_the_later_order_as_well_does_not_let_the_name_back()
    {
        var r = await SharedReportAsync();
        var orderId = await WrittenAgainAsync(CourtOrders.Seal, r, (CourtOrders.IncidentRecord, r.IncidentId));
        var later = await OrderedAsync(r, r.Suspect);
        await CarryOutAsync(later);

        await RestoreAsync();
        Assert.False((await CheckAsync()).NeedsAttention);

        await using (var db = CreateDb())
            Assert.False(await db.CourtOrders.AnyAsync(o => o.Id == later));
        Assert.Equal((true, true), await AskedAsync(orderId));
        await RefusedAsync(NotEntered, orderId, born: Born);
        await RefusedAsync(NotEntered, orderId, "Linus Harrowgate", Born);
        await EnterAsync(orderId, Other, OtherBorn);
    }

    /// <summary>A removal that the check could not do again yet leaves the person on the report. Entered then, they are asked about once it is done.</summary>
    [Fact]
    public async Task Details_entered_while_a_later_removal_waits_to_be_done_again_are_asked_about_after_it()
    {
        var r = await SharedReportAsync();
        var orderId = await WrittenAgainAsync(CourtOrders.Seal, r, (CourtOrders.IncidentRecord, r.IncidentId));
        var later = await OrderedAsync(r, r.Suspect);
        BackUp();
        await CarryOutAsync(later);
        await RestoreAsync();
        await TakeEvidenceAsync(r.ArrestId);
        Assert.True((await CheckAsync()).NeedsAttention);
        await EnterAsync(orderId, born: Born);

        await ClearTheWayAsync();
        Assert.False((await CheckAsync()).NeedsAttention);

        Assert.Equal((false, true), await AskedAsync(orderId));
        await AnswerAsync(orderId, stillOnRecord: false);
        await EndAsync(orderId);
        await AssertForgottenAsync(orderId, r.IncidentId);
    }

    /// <summary>Once somebody has said that the person is on none of the records, there is nobody whose name could be entered: nothing asks for one, and the register forgets them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nobody_is_asked_for_details_once_the_person_is_on_none_of_the_records(bool verified)
    {
        var r = await SharedReportAsync();
        var orderId = await WrittenAgainAsync(CourtOrders.Seal, r, (CourtOrders.IncidentRecord, r.IncidentId));
        if (verified)
            await EndAsync(orderId);
        await TakenOutAsync(r);

        await AnswerAsync(orderId, stillOnRecord: false);

        Assert.NotEqual(true, (await QueuedAsync(orderId))?.DetailsToEnter);
        Assert.False((await GetAsync(orderId)).DetailsToEnter);
        await RefusedAsync(NotThisOrder, orderId, born: Born);
        if (!verified)
            await EndAsync(orderId);
        await AssertForgottenAsync(orderId, r.IncidentId);
    }

    /// <summary>A later order had told this one while it named its person, and it was not verified yet: the journal has that they are on none of its records.</summary>
    [Fact]
    public async Task An_order_written_again_whose_person_was_out_of_every_record_already_asks_for_nothing()
    {
        var r = await SharedReportAsync();
        BackUp();
        var orderId = await SealingForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(orderId);
        await CarryOutAsync(await OrderedAsync(r, r.Suspect));
        await RestoreAsync();
        Assert.False((await CheckAsync()).NeedsAttention);

        Assert.Equal((false, false), await AskedAsync(orderId));
        await RefusedAsync(NotThisOrder, orderId, born: Born);
        await EndAsync(orderId);
        await AssertForgottenAsync(orderId, r.IncidentId);
    }

    /// <summary>
    /// Who is on a record by what the caller is not shown is not on it for them: the refusal is that of any name, and a name that is taken would say that it is there.
    /// </summary>
    [Theory]
    [InlineData(Permissions.RestrictedSensitive)]
    [InlineData(Permissions.ArrestRead)]
    public async Task A_person_who_is_on_a_report_by_an_arrest_the_caller_cannot_open_is_not_taken(string missing)
    {
        var r = await QuietArrestAsync("AR-26-DA1");
        await NoEntryPutsThemOnAsync(r.NameId, r.IncidentId);
        var orderId = await WrittenAgainAsync(() => SealingForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId)));
        if (missing == Permissions.RestrictedSensitive)
            await MarkAsync(r.ArrestId);

        // Whoever made the arrest opens it whatever it is marked.
        ActAs(UserB, AgencyA);
        ActWith(Clerk.Except([missing]).ToHashSet());
        Assert.True((await GetAsync(orderId)).DetailsToEnter);
        await RefusedAsync(NotEntered, orderId, born: Born);
        await RefusedAsync(NotEntered, orderId, "Linus Harrowgate", Born);

        ActWith(Clerk);
        await EnterAsync(orderId, born: Born);
        Assert.Equal(SubjectName, (await GetAsync(orderId)).SubjectName);
    }

    /// <summary>A filing is shown on its case alone, so of a case the caller cannot open it puts nobody on the report.</summary>
    [Fact]
    public async Task A_person_who_is_on_a_report_by_a_filing_of_a_case_the_caller_cannot_open_is_not_taken()
    {
        var r = await QuietArrestAsync("AR-26-DA3");
        await NoEntryPutsThemOnAsync(r.NameId, r.IncidentId);
        var caseId = await OpenCaseAsync(r.IncidentId);
        await DraftFilingAsync(caseId, r.NameId, r.ArrestId);
        var orderId = await WrittenAgainAsync(() => SealingForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId)));
        await MarkAsync(r.ArrestId);

        // Neither the arrest nor the case, which another investigator holds, is theirs to open.
        ActAs(UserB, AgencyA);
        var without = Clerk.Except([Permissions.RestrictedSensitive]).ToHashSet();
        ActWith(without, new Dictionary<string, PermissionScope> { [Permissions.CaseRead] = PermissionScope.Own });
        Assert.Null(await Send(new GetCaseFilingsQuery(caseId)));
        Assert.True((await GetAsync(orderId)).DetailsToEnter);
        await RefusedAsync(NotEntered, orderId, born: Born);

        // Who reads the case is shown the filing, and whom it is against.
        ActWith(without);
        Assert.Single((await Send(new GetCaseFilingsQuery(caseId)))!.Filings);
        await EnterAsync(orderId, born: Born);
        Assert.Equal(SubjectName, (await GetAsync(orderId)).SubjectName);
    }

    /// <summary>Of a record on which the person is not found somebody has to say whether they are, as where a later order left it in doubt (PR 10c): the queue asks.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_record_on_which_the_person_is_not_found_is_left_for_somebody_to_look_at(bool stillOnRecord)
    {
        var r = await SharedReportAsync();
        var another = await QuietArrestAsync("AR-26-DA2", "Brackenbury", "Thaddeus");
        var orderId = await WrittenAgainAsync(CourtOrders.Seal, r, (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, another.ArrestId));

        await EnterAsync(orderId, born: Born);

        var queued = await QueuedAsync(orderId);
        Assert.Equal((false, true), (queued!.DetailsToEnter, queued.PersonToCheck));
        Assert.Equal(another.ArrestId, Assert.Single((await GetAsync(orderId)).ScopeLines, l => l.PersonToCheck).RecordId);
        Assert.Single(PersonOf(Assert.Single(await SaidOfPersonAsync(orderId))).InDoubt);
        // It is a custodian's of records to know, as the order is.
        AsClerk();
        Assert.Null(await QueuedAsync(orderId));
        AsCustodian();

        await AnswerAsync(orderId, stillOnRecord);
        Assert.False((await QueuedAsync(orderId))!.PersonToCheck);
        Assert.Equal(!stillOnRecord, (await OrderInDbAsync(orderId)).ScopeLines.Single(l => l.RecordId == another.ArrestId).IsPersonOut);
        Assert.Equal(SubjectName, (await GetAsync(orderId)).SubjectName);
    }

    /// <summary>The flag of PR 10c's question is the same test as the page's: false for whoever may not be asked, with the order in their list for another reason.</summary>
    [Fact]
    public async Task The_queue_says_that_there_is_a_person_to_check_only_to_whoever_can_answer()
    {
        var r = await SharedReportAsync();
        var earlier = await EarlierAsync(CourtOrders.Seal, r.PersonId, (CourtOrders.IncidentRecord, r.IncidentId));
        await using (var db = CreateDb())
            await db.CourtOrders.Where(o => o.Id == earlier).ExecuteUpdateAsync(s => s.SetProperty(o => o.SubjectDateOfBirth, (DateOnly?)null));
        await TakenOutAsync(r);

        Assert.True((await QueuedAsync(earlier))!.PersonToCheck);
        var verified = new GetCourtOrdersQuery([CourtOrders.Verified]);
        Assert.True((await Send(verified)).Items.Single(o => o.Id == earlier).PersonToCheck);
        ActWith(Clerk.Except([Permissions.RecordsPseudonym]).ToHashSet());
        Assert.False((await Send(verified)).Items.Single(o => o.Id == earlier).PersonToCheck);
        Assert.Null(await QueuedAsync(earlier));
    }
}
