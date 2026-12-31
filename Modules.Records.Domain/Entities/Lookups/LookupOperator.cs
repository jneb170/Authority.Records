using System.Text.RegularExpressions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Lookups;

/// <summary>What the agency records of an operator (roadmap 1G.1, D7), copied from the state's own record of them.</summary>
/// <param name="StateUserId">The user ID the state issued: each ask carries it.</param>
/// <param name="CriminalHistory">The state lets them ask for criminal history; always with <see cref="LookupAccessLevel.Full"/>.</param>
/// <param name="CertificationEndsOn">The date the operator certification runs out, as the state gives it: no period is computed here.</param>
/// <param name="TrainingCompletedOn">The day the security awareness training was last completed; it covers a year (CJIS AT-2 a).</param>
public sealed record LookupOperatorDetails(
    string StateUserId, LookupAccessLevel AccessLevel, bool CriminalHistory, DateOnly CertificationEndsOn, DateOnly TrainingCompletedOn)
{
    /// <summary>Never the state's ID, wherever this lands.</summary>
    public override string ToString() => "(an operator's record)";
}

/// <summary>
/// One person of the agency as an operator of the state's system (roadmap 1G.1, D7; CJIS AT-2, IA-2): beside the permission, what lets them ask. The state's switch checks the
/// same things and is the authority; ours only refuses earlier. Kept by a holder of <c>lookup.operators</c>, never by the person it is about. A record is ended, never
/// deleted, and one state-issued ID has one active record in the agency, so two people never ask under one ID.
/// </summary>
public sealed partial class LookupOperator : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int StateUserIdMaxLength = 30;
    public const int AccessLevelMaxLength = 16;

    /// <summary>How long security awareness training covers a person (CJIS AT-2 a: before access, and every year). The policy's, so no setting.</summary>
    public const int TrainingYears = 1;

    private readonly List<LookupOperatorChange> _changes = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid UserId { get; private set; }
    public string StateUserId { get; private set; } = string.Empty;
    public LookupAccessLevel AccessLevel { get; private set; }
    public bool CriminalHistory { get; private set; }
    public DateOnly CertificationEndsOn { get; private set; }
    public DateOnly TrainingCompletedOn { get; private set; }

    /// <summary>When it was ended; null while it is in force.</summary>
    public DateTime? EndedAtUtc { get; private set; }

    /// <summary>Its history, newest last. Not loaded unless asked for; a change adds to it without loading it.</summary>
    public IReadOnlyCollection<LookupOperatorChange> Changes => _changes;

    private LookupOperator() { } // EF Core materialization.

    public LookupOperatorDetails Details => new(StateUserId, AccessLevel, CriminalHistory, CertificationEndsOn, TrainingCompletedOn);

    /// <summary>The last day the training covers.</summary>
    public DateOnly TrainingCoversThrough => TrainingCompletedOn.AddYears(TrainingYears);

    /// <summary>Records <paramref name="userId"/> as an operator. <paramref name="agencyToday"/> bounds the day of the training.</summary>
    public static LookupOperator Record(
        Guid jurisdictionId, Guid agencyId, Guid userId, LookupOperatorDetails details, DateOnly agencyToday, Guid byUserId, DateTime atUtc)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("An operator record belongs to an agency.");
        if (userId == Guid.Empty)
            throw new DomainException("lookup.operator.user", "Choose the person.");
        EnsureNotOwn(userId, byUserId);
        var next = Checked(details, agencyToday);
        var record = new LookupOperator { Id = Guid.NewGuid(), JurisdictionId = jurisdictionId, AgencyId = agencyId, UserId = userId };
        record.Take(next);
        record.Changed("recorded", $"Recorded. {Describe(next)}", byUserId, atUtc);
        return record;
    }

    /// <summary>Changes what is recorded. Details that do not change record nothing.</summary>
    public void Change(LookupOperatorDetails details, DateOnly agencyToday, Guid byUserId, DateTime atUtc)
    {
        EnsureActive();
        EnsureNotOwn(UserId, byUserId);
        var next = Checked(details, agencyToday);
        var before = Details;
        if (next == before)
            return;
        Take(next);
        var parts = new List<string>();
        if (before.StateUserId != next.StateUserId) parts.Add("state-issued ID");
        if (before.AccessLevel != next.AccessLevel) parts.Add("access level");
        if (before.CriminalHistory != next.CriminalHistory) parts.Add("criminal history");
        if (before.CertificationEndsOn != next.CertificationEndsOn) parts.Add("certification date");
        if (before.TrainingCompletedOn != next.TrainingCompletedOn) parts.Add("training date");
        Changed("changed: " + string.Join(", ", parts), $"Changed. {Describe(next)}", byUserId, atUtc);
    }

    /// <summary>Ends it: the person can ask nothing until another is recorded. One's own may be ended by anyone who keeps the records, that person included: it only takes away.</summary>
    public void End(Guid byUserId, DateTime atUtc)
    {
        EnsureActive();
        EndedAtUtc = atUtc;
        Changed("ended", "Ended.", byUserId, atUtc);
    }

    /// <summary>Why this record does not let its person ask on <paramref name="agencyToday"/>; <see cref="LookupRefusal.None"/> when it does. The day a date names still counts.</summary>
    public LookupRefusal RefusalOn(DateOnly agencyToday)
    {
        if (EndedAtUtc is not null)
            return LookupRefusal.NotAnOperator;
        if (CertificationEndsOn < agencyToday)
            return LookupRefusal.CertificationExpired;
        // A date of training still to come was refused when it was recorded; one that reads so now covers nothing.
        return TrainingCoversThrough < agencyToday || TrainingCompletedOn > agencyToday ? LookupRefusal.TrainingExpired : LookupRefusal.None;
    }

    /// <summary>Never deleted: ended.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("lookup.operator.never-deleted", "An operator record is never deleted. End it instead.");

    /// <summary>The state's ID as it is kept: trimmed, in capitals; null for one that is no ID.</summary>
    public static string? NormalizedStateUserId(string? value)
    {
        var id = value?.Trim().ToUpperInvariant();
        return id is { Length: > 0 and <= StateUserIdMaxLength } && StateUserIdPattern().IsMatch(id) ? id : null;
    }

    private static LookupOperatorDetails Checked(LookupOperatorDetails details, DateOnly agencyToday)
    {
        var id = NormalizedStateUserId(details.StateUserId)
            ?? throw new DomainException("lookup.operator.state-id",
                $"The user ID the state issued is 1 to {StateUserIdMaxLength} letters, digits, periods, hyphens and underscores.");
        if (!Enum.IsDefined(details.AccessLevel))
            throw new DomainException("lookup.operator.level", "Choose the access level the state gave.");
        if (details.TrainingCompletedOn > agencyToday)
            throw new DomainException("lookup.operator.training", "The day the training was completed is today or earlier.");
        return details with { StateUserId = id, CriminalHistory = details.CriminalHistory || details.AccessLevel == LookupAccessLevel.Full };
    }

    private static string Describe(LookupOperatorDetails d) =>
        $"State-issued ID {d.StateUserId}; {LookupLabels.Of(d.AccessLevel).ToLowerInvariant()}{(d.CriminalHistory ? ", criminal history included" : "")}; "
        + $"certified through {d.CertificationEndsOn:yyyy-MM-dd}; trained {d.TrainingCompletedOn:yyyy-MM-dd}.";

    private void Take(LookupOperatorDetails d) =>
        (StateUserId, AccessLevel, CriminalHistory, CertificationEndsOn, TrainingCompletedOn) =
        (d.StateUserId, d.AccessLevel, d.CriminalHistory, d.CertificationEndsOn, d.TrainingCompletedOn);

    private void Changed(string what, string summary, Guid byUserId, DateTime atUtc)
    {
        AddDomainEvent(new LookupOperatorChangedDomainEvent(Id, AgencyId, UserId, what));
        _changes.Add(LookupOperatorChange.For(this, summary, byUserId, atUtc));
    }

    private void EnsureActive()
    {
        if (EndedAtUtc is not null)
            throw new DomainException("lookup.operator.ended", "This operator record has ended. Record the person again.");
    }

    private static void EnsureNotOwn(Guid userId, Guid byUserId)
    {
        if (userId == byUserId)
            throw new DomainException("lookup.operator.own", "You cannot record yourself as an operator. Ask another person who keeps the operators.");
    }

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9._\-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex StateUserIdPattern();
}

/// <summary>One change of an operator record: who made it, when, and what the record said after it.</summary>
public sealed class LookupOperatorChange
{
    public const int SummaryMaxLength = 300;

    public Guid Id { get; private set; }
    public Guid OperatorId { get; private set; }
    public Guid AgencyId { get; private set; }
    public DateTime ChangedAtUtc { get; private set; }
    public Guid ChangedByUserId { get; private set; }
    public string Summary { get; private set; } = string.Empty;

    private LookupOperatorChange() { } // EF Core materialization.

    internal static LookupOperatorChange For(LookupOperator of, string summary, Guid byUserId, DateTime atUtc) => new()
    {
        Id = Guid.NewGuid(),
        OperatorId = of.Id,
        AgencyId = of.AgencyId,
        ChangedAtUtc = atUtc,
        ChangedByUserId = byUserId,
        Summary = summary,
    };
}
