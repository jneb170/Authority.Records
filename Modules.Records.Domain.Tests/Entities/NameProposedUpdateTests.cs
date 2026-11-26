using System.Text.Json;
using Authority.Records.Testing;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class NameProposedUpdateTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid NameId = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 22, 20, 0, 0, DateTimeKind.Utc);

    private static NameProposedUpdate Proposal() => NameProposedUpdate.FromAutoLink(
        Jurisdiction, NameId, Agency, User, ["Height", "Social Security number"],
        new NameProposedValues { HeightInches = 70, SocialSecurityNumber = "123-45-6789" }, Now);

    [Fact]
    public void FromAutoLink_IsPending_AndItsEventNamesFieldsOnly()
    {
        var proposal = Proposal();

        Assert.Equal((NameProposedUpdateStatuses.Pending, NameProposedUpdateSources.AutoLink), (proposal.Status, proposal.Source));
        Assert.Equal(["Height", "Social Security number"], proposal.Fields);
        var raised = Assert.IsType<NameUpdateProposedDomainEvent>(Assert.Single(proposal.DomainEvents));
        Assert.Equal((proposal.Id, NameId), (raised.ProposalId, raised.NameId));
        Assert.Equal(["Height", "Social Security number"], raised.Fields);
        var ssnFragments = IdentifierLeakAssert.SsnFragments("123-45-6789");
        IdentifierLeakAssert.NotInText(raised.ToString(), ssnFragments);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(raised, raised.GetType()), ssnFragments); // as the outbox stores it
    }

    [Fact]
    public void FromAutoLink_NeedsFieldsAndAName()
    {
        Assert.Throws<DomainException>(() => NameProposedUpdate.FromAutoLink(Jurisdiction, NameId, Agency, User, [], new(), Now));
        Assert.Throws<DomainException>(() => NameProposedUpdate.FromAutoLink(Jurisdiction, Guid.Empty, Agency, User, ["Height"], new(), Now));
        Assert.Throws<DomainException>(() => NameProposedUpdate.FromAutoLink(Jurisdiction, NameId, Agency, User, ["A|B"], new(), Now));
    }

    [Fact]
    public void A_proposal_is_resolved_once()
    {
        var applied = Proposal();
        applied.MarkApplied(User, Now);
        Assert.Equal((NameProposedUpdateStatuses.Applied, User, Now), (applied.Status, applied.ResolvedByUserId, applied.ResolvedAtUtc));
        var resolved = Assert.IsType<NameProposedUpdateResolvedDomainEvent>(applied.DomainEvents.Last());
        Assert.Equal(NameProposedUpdateStatuses.Applied, resolved.Outcome);
        Assert.Throws<DomainException>(() => applied.Dismiss(User, Now));

        var dismissed = Proposal();
        dismissed.Dismiss(User, Now);
        Assert.Equal(NameProposedUpdateStatuses.Dismissed, dismissed.Status);
        Assert.Throws<DomainException>(() => dismissed.MarkApplied(User, Now));
    }

    [Fact]
    public void Proposals_are_not_deleted()
    {
        Assert.Throws<DomainException>(() => Proposal().SoftDelete(User));
    }
}
