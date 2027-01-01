using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// The recipient of a return as a link of the shared name index (roadmap 1.11 PR 5b-2, D17): a merge moves it on every agency's requests, open
/// or closed, and its undo moves it back, telling whoever does either nothing; a relink is a change of the request; and it is listed and counted
/// only for who works on such requests.
/// </summary>
public sealed partial class EvidenceHoldFlowTests
{
    private const string SamePerson = "Same person: licence matches";

    private async Task<(Guid? Recipient, EvidenceDispositionStatus Status, int TermsVersion)> RecipientAsync(Guid request)
    {
        await using var db = CreateDb();
        var read = await db.EvidenceDispositionRequests.AsNoTracking().IgnoreQueryFilters().SingleAsync(r => r.Id == request);
        return (read.RecipientNameId, read.Status, read.TermsVersion);
    }

    private async Task<long> NameNumberAsync(Guid name)
    {
        await using var db = CreateDb();
        return await db.Names.IgnoreQueryFilters().Where(n => n.Id == name).Select(n => n.RecordNumber).SingleAsync();
    }

    /// <summary>A reviewer of the other agency, with every permission.</summary>
    private void AsOtherAgency()
    {
        ActAs(UserB, AgencyB);
        ActWith(Everything);
    }

    [Fact]
    public async Task A_merge_in_another_agency_moves_the_recipient_of_open_and_closed_requests_and_its_undo_moves_them_back_and_neither_says_so()
    {
        var drop = await RoomAsync();
        AsCommander();
        var (survivor, retired) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Brooks", "Hanna"));
        var (coat, bag) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var back = GiveBack with { RecipientNameId = retired };
        var approved = await ApprovedAsync(Return, back, coat);
        var closed = await ApprovedAsync(Return, back, bag);
        await GiveBackAsync(closed, StolenCheck, items: [bag]);

        AsOtherAgency();
        Assert.DoesNotContain(await Send(new GetNameLinksQuery(retired)), l => l.RecordType == NameLinkRecordTypes.EvidenceRecipient);
        var merge = await Send(new MergeNamesCommand(survivor, retired, [], SamePerson));
        Assert.Equal((0, 0), (merge.ReportLinksMoved, merge.InvolvementsLeft));
        // The same person, so what was approved stands, and what was given back stays as it was.
        Assert.Equal((survivor, EvidenceDispositionStatus.Approved, 1), await RecipientAsync(approved));
        Assert.Equal((survivor, EvidenceDispositionStatus.Completed, 1), await RecipientAsync(closed));

        AsCustodian();
        var read = await ReadAsync(approved);
        Assert.Equal((survivor, "Brooks, Hanna", true), (read.Terms.RecipientNameId!.Value, read.Terms.RecipientName, read.Items.Single().CallerMayCarryOut));
        // Whoever hands it over is told that the record is another now, to compare the two first.
        Assert.True(read.Terms.RecipientMergedSince);
        // Saying again who it goes back to, by either record, changes nothing.
        foreach (var same in new[] { survivor, retired })
            Assert.Equal(1, (await Send(new ChangeDispositionRequestCommand(approved, 1, back with { RecipientNameId = same }))).TermsVersion);

        AsOtherAgency();
        var undone = await Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"));
        Assert.Equal((0, 0), (undone.ItemsMovedBack, undone.ItemsKept));
        Assert.Equal((retired, EvidenceDispositionStatus.Approved, 1), await RecipientAsync(approved));
        Assert.Equal((retired, EvidenceDispositionStatus.Completed, 1), await RecipientAsync(closed));
        AsCustodian();
        Assert.False((await ReadAsync(approved)).Terms.RecipientMergedSince);
        await GiveBackAsync(approved, StolenCheck, items: [coat]);
        Assert.Equal("Brooks, Hanna", (await ReleaseOfAsync(coat)).RecipientName);

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.RecordType == AuditSubjects.EvidenceDisposition && r.Message.Contains("followed a merge")).ToListAsync();
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r =>
        {
            // The rows of the agency that has the evidence, though another one merged the names.
            Assert.Equal(("Warning", (Guid?)AgencyA), (r.Severity, r.AgencyId));
            foreach (var word in new[] { "Brooks", "Hanna", survivor.ToString(), retired.ToString() })
                Assert.DoesNotContain(word, r.Message + AuditLogValues.WithoutValues(r.Payload), StringComparison.OrdinalIgnoreCase);
            // The old and the new record are among the values, which take opening the request; its name as approved never changed.
            Assert.Contains(survivor.ToString(), r.Payload, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Brooks", r.Payload, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>What was approved says who it goes back to: the chain and the receipt keep that name, though the record has another now.</summary>
    [Fact]
    public async Task An_item_handed_over_after_a_merge_goes_back_to_the_name_that_was_approved()
    {
        var drop = await RoomAsync();
        AsCommander();
        var (survivor, retired) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Brooks", "Hanna"));
        var coat = await ShelvedItemAsync(drop);
        var approved = await ApprovedAsync(Return, GiveBack with { RecipientNameId = retired }, coat);
        AsCommander();
        await Send(new MergeNamesCommand(survivor, retired, [], SamePerson));
        await GiveBackAsync(approved, StolenCheck, items: [coat]);
        var release = await ReleaseOfAsync(coat);
        Assert.Equal("Brooks, Hanna", release.RecipientName);
        Assert.Equal("Brooks, Hanna", FieldOf(await Send(new PrintEvidenceReceiptCommand([new(coat.Item, release.Id)])), "Returned to"));
        Assert.Equal((survivor, EvidenceDispositionStatus.Completed, 1), await RecipientAsync(approved));
    }

    /// <summary>The record moves with a merge of names, or with new terms, and by nothing else (<c>EvidenceAppendOnlyGuard</c>).</summary>
    [Fact]
    public async Task No_save_moves_the_recipient_of_a_request_but_a_merge_or_new_terms()
    {
        var drop = await RoomAsync();
        AsCommander();
        var (named, other) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Okafor", "Chidi"));
        var (coat, bag) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var approved = await ApprovedAsync(Return, GiveBack with { RecipientNameId = named }, coat);
        var closed = await ApprovedAsync(Return, GiveBack with { RecipientNameId = named }, bag);
        await GiveBackAsync(closed, StolenCheck, items: [bag]);
        foreach (var request in new[] { approved, closed })
        {
            await using var db = CreateDb();
            (await db.EvidenceDispositionRequests.IgnoreQueryFilters().Include(r => r.TermsVersions).SingleAsync(r => r.Id == request)).MoveRecipient(named, other);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Equal(named, (await RecipientAsync(request)).Recipient);
        }

        // Nor does a merge change anything else of a request that is over.
        AsCommander();
        var merge = (await Send(new MergeNamesCommand(other, await CreateNameAsync("Okafor", "Chidy"), [], SamePerson))).MergeId;
        foreach (var more in new[] { true, false })
        {
            await using var db = CreateDb();
            db.Entry(await db.NameMerges.IgnoreQueryFilters().SingleAsync(m => m.Id == merge)).State = EntityState.Modified;
            var request = await db.EvidenceDispositionRequests.IgnoreQueryFilters().Include(r => r.TermsVersions).SingleAsync(r => r.Id == closed);
            request.MoveRecipient(named, other);
            if (more)
                db.Entry(request).Property(r => r.Status).CurrentValue = EvidenceDispositionStatus.Approved;
            var refused = await Record.ExceptionAsync(() => db.SaveChangesAsync());
            Assert.Equal(more, refused is InvalidOperationException);
        }
        Assert.Equal((other, EvidenceDispositionStatus.Completed, 1), await RecipientAsync(closed));
    }

    [Fact]
    public async Task An_undone_merge_leaves_a_recipient_changed_since_and_follows_a_chain_of_merges()
    {
        var drop = await RoomAsync();
        AsCommander();
        var (survivor, retired, first, other) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Brooks", "Hanna"), await CreateNameAsync("Brooks", "Hana"),
            await CreateNameAsync("Okafor", "Chidi"));
        var (changed, kept, chained) = (await AskAsync(Return, GiveBack with { RecipientNameId = retired }, (await ShelvedItemAsync(drop)).Item),
            await AskAsync(Return, GiveBack with { RecipientNameId = survivor }, (await ShelvedItemAsync(drop)).Item),
            await AskAsync(Return, GiveBack with { RecipientNameId = first }, (await ShelvedItemAsync(drop)).Item));

        AsCommander();
        await Send(new MergeNamesCommand(retired, first, [], SamePerson));
        var merge = await Send(new MergeNamesCommand(survivor, retired, [], SamePerson));
        foreach (var request in new[] { changed, kept, chained })
            Assert.Equal(survivor, (await RecipientAsync(request.Id)).Recipient);
        AsCustodian();
        await Send(new ChangeDispositionRequestCommand(changed.Id, 1, GiveBack with { RecipientNameId = other }));

        AsCommander();
        await Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"));
        Assert.Equal((other, survivor, retired), ((await RecipientAsync(changed.Id)).Recipient!.Value, (await RecipientAsync(kept.Id)).Recipient!.Value,
            (await RecipientAsync(chained.Id)).Recipient!.Value));
    }

    [Fact]
    public async Task A_relink_sends_the_items_to_someone_else_and_is_signed_off_and_approved_again()
    {
        var drop = await RoomAsync();
        AsCommander();
        var (named, meant) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Okafor", "Chidi"));
        var coat = await ShelvedItemAsync(drop);
        var asked = await ApprovedAsync(Return, GiveBack with { RecipientNameId = named }, coat);
        RelinkNameRecordCommand Relink(Guid from, Guid to) => new(NameLinkRecordTypes.EvidenceRecipient, asked, from, to, "Zebra: the owner was the neighbour");

        // Another agency, a stale record and someone without custody of evidence change nothing; what they are told is the same but for the last.
        AsOtherAgency();
        var notTheirs = await Assert.ThrowsAnyAsync<Exception>(() => Send(Relink(named, meant)));
        AsCommander();
        var stale = await Assert.ThrowsAnyAsync<Exception>(() => Send(Relink(Guid.NewGuid(), meant)));
        Assert.Equal((notTheirs.GetType(), notTheirs.Message), (stale.GetType(), stale.Message));
        AsCommander(Permissions.EvidenceCustody);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(Relink(named, meant)));
        Assert.Equal((named, EvidenceDispositionStatus.Approved, 1), await RecipientAsync(asked));

        AsCommander();
        Assert.False(Assert.Single(await Send(new GetNameLinksQuery(named)), l => l.RecordId == asked).IsFixed);
        await Send(Relink(named, meant));
        // The trail finds the act under the request as well as under the two names.
        Assert.Contains(AuditSubject.ById(AuditSubjects.EvidenceDisposition, asked), LastRowNames(nameof(RelinkNameRecordCommand)));
        Assert.Equal((meant, EvidenceDispositionStatus.Requested, 2), await RecipientAsync(asked));
        var read = await ReadAsync(asked);
        Assert.Equal(("Okafor, Chidi", "Zebra: the owner was the neighbour", GiveBack.Reason), (read.Terms.RecipientName, read.Terms.RelinkReason, read.Terms.Reason));
        Assert.Equal(EvidenceDispositionSignOffs.Default, read.Items.Single().SignOffsNeeded);

        // Once given back, it is what happened.
        await ProsecutorSignsAsync(asked, 2, coat);
        AsCommander();
        await Send(new SignOffAsCaseOfficerCommand(asked, 2, [coat.Item]));
        AsApprover();
        await Send(new DecideEvidenceDispositionCommand(asked, 2, true, [coat.Item]));
        await GiveBackAsync(asked, StolenCheck, version: 2, items: [coat]);
        AsCommander();
        await Assert.ThrowsAsync<DomainException>(() => Send(Relink(meant, named)));
        // Which the name's page says, so it does not offer what is refused.
        Assert.True(Assert.Single(await Send(new GetNameLinksQuery(meant)), l => l.RecordId == asked).IsFixed);
        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Message.Contains("recipient's name record corrected"));
        foreach (var word in new[] { "Zebra", "Brooks", "Okafor", named.ToString(), meant.ToString() })
            Assert.DoesNotContain(word, row.Message + AuditLogValues.WithoutValues(row.Payload), StringComparison.OrdinalIgnoreCase);
        // The two records are among the values, which take opening the request. What was typed on it, and the names it holds, are only said to have changed.
        Assert.All([named.ToString(), meant.ToString()], word => Assert.Contains(word, row.Payload, StringComparison.OrdinalIgnoreCase));
        Assert.All(["Zebra", "Brooks", "Okafor"], word => Assert.DoesNotContain(word, row.Payload, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A victim the caller is shown by a pseudonym is not theirs to move, and a right guess at them is answered as a wrong one.</summary>
    [Fact]
    public async Task A_relink_by_someone_who_may_not_see_the_recipient_or_one_before_changes_nothing()
    {
        var drop = await RoomAsync();
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var coat = await ShelvedItemAsync(drop);
        var victim = await PseudonymousVictimAsync(coat, "Pseudovictim");
        AsCommander();
        var (mother, other) = (await CreateNameAsync("Vance", "Ruth"), await CreateNameAsync("Okafor", "Chidi"));
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        var asked = (await Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { RecipientNameId = victim }, [coat.Item]))).Id;
        RelinkNameRecordCommand Relink(Guid from) => new(NameLinkRecordTypes.EvidenceRecipient, asked, from, other, "Zebra: the owner was the neighbour");

        AsCommander(Permissions.RecordsPseudonym);
        var (right, wrong) = (await Assert.ThrowsAnyAsync<Exception>(() => Send(Relink(victim))), await Assert.ThrowsAnyAsync<Exception>(() => Send(Relink(Guid.NewGuid()))));
        Assert.Equal((wrong.GetType(), wrong.Message), (right.GetType(), right.Message));
        Assert.Equal((victim, EvidenceDispositionStatus.Requested, 1), await RecipientAsync(asked));

        // Changed since to someone they do see: the request says that part of it is out of their sight, and so does this.
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        await Send(new ChangeDispositionRequestCommand(asked, 1, GiveBack with { RecipientNameId = mother }));
        AsCommander(Permissions.RecordsPseudonym);
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(Relink(mother))));
        Assert.Equal((mother, EvidenceDispositionStatus.Requested, 2), await RecipientAsync(asked));
        AsCommander();
        await Send(Relink(mother));
        Assert.Equal((other, EvidenceDispositionStatus.Requested, 3), await RecipientAsync(asked));
    }

    /// <summary>
    /// A second name record of the victim, one nobody has merged into theirs, is the victim to whoever the item's own report shows the pseudonym: as
    /// the owner that report records, as whom somebody else gave the item back to, and on paper.
    /// </summary>
    [Fact]
    public async Task A_duplicate_record_of_a_victim_is_no_more_named_as_whom_an_item_goes_back_to()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        var shown = AuditSubject.ById(AuditSubjects.VictimPseudonym, await PseudonymAsync(await PseudonymousVictimAsync(coat, "Pseudovictim", onTheReport: true)));
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        AsCommander();
        var (duplicate, other) = (await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1)), await CreateNameAsync("Okafor", "Chidi"));
        await OwnedByAsync(coat, duplicate);

        // With nobody named, as where the report records no owner; and named, as a record that is not there.
        AsCustodian();
        const string field = "Terms.RecipientNameId";
        Assert.Equal(field, await FieldAsync(() => Send(new RequestEvidenceDispositionCommand(Return, GiveBack, [coat.Item]))));
        Assert.Equal(field, await FieldAsync(() => Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { RecipientNameId = duplicate }, [coat.Item]))));
        var first = (await Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { RecipientNameId = other }, [coat.Item]))).Id;
        Assert.Equal(field, await FieldAsync(() => Send(new ChangeDispositionRequestCommand(first, 1, GiveBack with { RecipientNameId = duplicate }))));
        // Nor by moving the request from one name record to the other.
        AsCommander(Permissions.RecordsPseudonym);
        Assert.Equal("name.link.target", await CodeAsync(() => Send(new RelinkNameRecordCommand(NameLinkRecordTypes.EvidenceRecipient, first, other, duplicate, "Wrong person."))));
        AsCustodian();
        await Send(new CancelEvidenceDispositionCommand(first, "Asked by somebody else."));

        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        var asked = (await Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { Reason = "Alma Pseudovictim asked for it." }, [coat.Item]))).Id;
        Assert.Equal((duplicate, "Pseudovictim, Alma"), await NamedAsync());
        Assert.Contains(shown, LastRowNames(nameof(GetEvidenceDispositionQuery)));
        AsCustodian();
        Assert.Equal(((Guid?)null, null), await NamedAsync());
        Assert.DoesNotContain(shown, LastRowNames(nameof(GetEvidenceDispositionQuery)));
        Assert.Equal("A.B. (pseudonym)", FieldOf(await PrintRequestAsync(asked), "Back to"));
        Assert.DoesNotContain("Pseudovictim", Words(await PrintRequestAsync(asked)), StringComparison.OrdinalIgnoreCase);
        // The record's own page names neither the request nor the report.
        AsCommander(Permissions.RecordsPseudonym);
        Assert.All(await Send(new GetNameLinksQuery(duplicate)), l => Assert.Equal(GetNameLinksHandler.WithheldType, l.RecordType));

        // Changed to somebody else, it still says that it once named somebody they may not see.
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        await Send(new ChangeDispositionRequestCommand(asked, 1, GiveBack with { RecipientNameId = other }));
        AsCustodian();
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(new ChangeDispositionRequestCommand(asked, 2, GiveBack with { RecipientNameId = other }))));
        // So it does once that record is merged into yet another of the victim's, which no version of the request names.
        AsCommander();
        await Send(new MergeNamesCommand(await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1)), duplicate, [], "Same person"));
        AsCustodian();
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(new ChangeDispositionRequestCommand(asked, 2, GiveBack with { RecipientNameId = other }))));

        async Task<(Guid?, string?)> NamedAsync()
        {
            var terms = (await Send(new GetEvidenceDispositionQuery(asked)))!.Terms;
            Assert.Equal(terms.RecipientName is null, terms.RecipientNotShown);
            return (terms.RecipientNameId, terms.RecipientName);
        }
    }

    /// <summary>
    /// The report lists the duplicate as well, and copied the victim's name from it before the record was corrected. The papers of the return say the
    /// pseudonym, whoever prints them, and not the name the record has now: beside the report's number it says who the victim is.
    /// </summary>
    [Fact]
    public async Task The_papers_of_a_return_to_a_duplicate_corrected_since_the_report_copied_it_say_the_pseudonym()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        var shown = AuditSubject.ById(AuditSubjects.VictimPseudonym, await PseudonymAsync(await PseudonymousVictimAsync(coat, "Pseudovictim", onTheReport: true)));
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        AsCommander();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, coat.Incident, duplicate, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Names.Where(n => n.Id == duplicate).ExecuteUpdateAsync(s => s.SetProperty(n => n.LastOrBusinessName, "Marsh")));

        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        var asked = (await Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { RecipientNameId = duplicate }, [coat.Item]))).Id;
        await BothSignAsync(asked, coat);
        AsApprover();
        await ApproveAsync(asked, coat);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        await Send(new CarryOutEvidenceDispositionCommand(asked, 1, [coat.Item], Attestations: StolenCheck, Identification: EvidenceIdentification.DriverLicense));
        var release = await ReleaseOfAsync(coat);

        Assert.Equal("Marsh, Alma", (await Send(new GetEvidenceChainQuery(coat.Item)))!.Events.Single(e => e.Id == release.Id).RecipientName);
        Assert.Contains(shown, LastRowNames(nameof(GetEvidenceChainQuery)));
        foreach (var more in new[] { Array.Empty<string>(), [Permissions.RecordsPseudonym] })
        {
            As(Custodian, RoleNames.EvidenceTechnician, more);
            Assert.Equal("A.B. (pseudonym)", FieldOf(await Send(new PrintEvidenceReceiptCommand([new(coat.Item, release.Id)])), "Returned to"));
            Assert.Equal("A.B. (pseudonym)", FieldOf(await PrintRequestAsync(asked), "Back to"));
            var chain = Words(await Send(new PrintEvidenceChainCommand(coat.Item)));
            Assert.Contains("A.B. (pseudonym)", chain, StringComparison.Ordinal);
            Assert.DoesNotContain("Marsh", chain, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Somebody under the name that the victim's record had before can be the victim, or can have been typed on that record by mistake (roadmap 1.29, D17). No pseudonym says
    /// who it is, so where their own record is closed to whoever prints, nothing typed of the return is printed for them, as of anybody else out of sight.
    /// </summary>
    [Fact]
    public async Task The_papers_of_a_return_to_somebody_out_of_sight_who_only_can_be_the_victim_tell_nothing_of_it()
    {
        var drop = await RoomAsync();
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var coat = await ShelvedItemAsync(drop);
        AsCommander();
        var victim = await CreateNameAsync("Brooks", "Hannah", new DateTime(1980, 6, 1));
        await EditNameAsync(victim, c => c with { LastOrBusinessName = "Pseudovictim", FirstName = "Alma" });
        var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, coat.Incident, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(entry, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var recipient = await CreateNameAsync("Brooks", "Hannah");
        var terms = GiveBack with { RecipientNameId = recipient, OrderCourt = "296th District Court", OrderNumber = "296-114", OrderCondition = "Kept for the trial of her brother." };

        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        var asked = (await Send(new RequestEvidenceDispositionCommand(Return, terms, [coat.Item]))).Id;
        await BothSignAsync(asked, coat);
        AsApprover();
        await ApproveAsync(asked, coat);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        await Send(new CarryOutEvidenceDispositionCommand(asked, 1, [coat.Item], Receipt: new EvidencePartyReceipt("Theo Brooks"), Attestations: StolenCheck,
            Identification: EvidenceIdentification.DriverLicense));
        var receipt = new PrintEvidenceReceiptCommand([new(coat.Item, (await ReleaseOfAsync(coat)).Id)]);
        Assert.Equal("Name withheld", FieldOf(await Send(receipt), "Returned to"));

        AsCommander();
        await OnlyAJuvenileElsewhereAsync(recipient);
        foreach (var more in new[] { Array.Empty<string>(), [Permissions.RecordsPseudonym] })
        {
            As(Custodian, RoleNames.EvidenceTechnician, more);
            Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(receipt)));
            foreach (var paper in new[] { Words(await PrintRequestAsync(asked)), Words(await Send(new PrintEvidenceChainCommand(coat.Item))) })
                foreach (var told in new[] { "296th", "296-114", "trial", "Brooks", "A.B.", "Name withheld" })
                    Assert.DoesNotContain(told, paper, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>What the request's last row in the audit trail names.</summary>
    private IReadOnlyList<AuditSubject> LastRowNames(string requestName) => _audit.Entries.Last(e => e.RequestName == requestName).Subjects;

    private async Task ProsecutorSignsAsync(Guid request, int version, Held item)
    {
        AsCustodian(Custodian2);
        await Send(new RecordProsecutorSignOffCommand(request, version, [item.Item], Reyes with { SignedOn = Today() }));
    }

    [Fact]
    public async Task The_link_is_listed_and_counted_only_for_who_works_on_disposals_and_sees_an_item_of_it()
    {
        var drop = await RoomAsync();
        AsCommander();
        var (owner, other) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Okafor", "Chidi"));
        var coat = await ShelvedItemAsync(drop);
        var asked = await AskAsync(Return, GiveBack with { RecipientNameId = owner }, coat.Item);
        var (ownerNumber, otherNumber) = (await NameNumberAsync(owner), await NameNumberAsync(other));

        async Task<(int Links, int? Counted)> SeenAsync() =>
            ((await Send(new GetNameLinksQuery(owner))).Count(l => l.RecordType == NameLinkRecordTypes.EvidenceRecipient && l.RecordId == asked.Id),
                (await Send(new GetNameMergePreviewQuery(ownerNumber, otherNumber)))!.First.EvidenceReturns);
        AsCommander();
        Assert.Equal((1, 1), await SeenAsync());
        Assert.Equal($"/app/evidence/dispositions/{asked.Id}",
            (await Send(new GetNameLinksQuery(owner))).Single(l => l.RecordType == NameLinkRecordTypes.EvidenceRecipient).Url);
        AsCommander(Permissions.EvidenceCustody);
        Assert.Equal((1, 1), await SeenAsync());
        // Null, which is not to say that there are none.
        AsCommander(Permissions.EvidenceCustody, Permissions.EvidenceApproveDisposition);
        Assert.Equal((0, null), await SeenAsync());
        AsCommander(Permissions.EvidenceRead);
        Assert.Equal((0, null), await SeenAsync());
        AsOtherAgency();
        Assert.Equal((0, 0), await SeenAsync());

        // An item out of the reviewer's sight takes its request with it.
        await RestrictAsync(coat.Incident);
        AsCommander(Permissions.EvidenceCustody, Permissions.RestrictedInternal);
        ActAs(Boss, AgencyA);
        Assert.Equal((0, 0), await SeenAsync());
    }
}
