using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.AcknowledgeAuditAlert;
using Modules.Records.Application.Admin.Commands.VerifyAuditIntegrity;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Tests.Admin;

/// <summary>
/// The audit integrity requests (roadmap 1.4 PR 5e): what an agency's reader is shown of the shared logs (D20), how an
/// acknowledgement's refusals are classified, the reason's bounds and scrubbing, the verification's throttle, and their
/// own wording on the audit row.
/// </summary>
public sealed class AuditIntegrityRequestsTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly string Own = $"access:{Jurisdiction:D}:{Agency:D}";
    private static readonly string Others = $"access:{Jurisdiction:D}:{Other:D}";
    private static readonly string Records = $"records:{Jurisdiction:D}";
    private static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    private static AuditBreakState Break(string chainId, long sequence, bool acknowledged = false, bool checksOut = true) => new(
        Guid.NewGuid(), chainId, 1, sequence, "AlteredRow", Now, "Entry altered.", acknowledged ? Now : null, acknowledged ? User : null,
        acknowledged ? "A known exception, checked." : null, checksOut);

    private static AuditAlertState Alert(string kind, string? chainId, bool checksOut = true) => new(
        Guid.NewGuid(), kind, chainId, null, "Seen.", Now, Now, 1, null, null, null, checksOut);

    private static AuditChainState Chain(string chainId, params AuditBreakState[] breaks) =>
        new(chainId, 10, Now, 10, Now, Now, null, breaks.Count(b => b.AcknowledgedUtc is null), breaks);

    [Fact]
    public void An_agency_reader_sees_its_own_log_in_full_and_each_shared_log_only_as_healthy_or_not()
    {
        var snapshot = new AuditIntegritySnapshot(Now, 1,
            [Chain(Own, Break(Own, 3, acknowledged: true)), Chain(Records, Break(Records, 7)), Chain(AuditChainNames.AccessSystem)],
            [Alert(AuditAlertKinds.WriteFailed, Own), Alert(AuditAlertKinds.SealerBehind, null), Alert(AuditAlertKinds.Break, Records)],
            Now);

        var view = AuditStatusViews.For(AuditIntegrityScope.Agency(Jurisdiction, Agency), snapshot);

        var own = Assert.Single(view.Logs);
        Assert.Equal(Own, own.ChainId);
        Assert.Empty(own.OpenBreaks);
        Assert.Single(own.AcknowledgedBreaks);
        // An acknowledged break no longer counts against the log; its open alert does.
        Assert.False(own.Healthy);
        var alert = Assert.Single(view.Alerts);
        Assert.Equal((AuditAlertKinds.WriteFailed, true), (alert.Kind, alert.Acknowledgeable));
        Assert.Equal(
            [("The jurisdiction's change log", false), ("The system's change log", true), ("The system's access log", true),
             ("The integrity records", true), ("The audit trail as a whole", false)],
            view.SharedLogs.Select(s => (s.Name, s.Healthy)));
        Assert.False(view.Healthy);
    }

    [Fact]
    public void Only_an_audit_manager_is_shown_what_the_checks_found_and_who_acknowledged_what_and_why()
    {
        var snapshot = new AuditIntegritySnapshot(Now, 1,
            [Chain(Own, Break(Own, 3, acknowledged: true), Break(Own, 5))],
            [Alert(AuditAlertKinds.WriteFailed, Own)],
            Now);
        var scope = AuditIntegrityScope.Agency(Jurisdiction, Agency);

        // Command (audit.read): that there are breaks and an alert, not their detail, nor who acknowledged one or why (D20).
        var reader = AuditStatusViews.For(scope, snapshot);
        var log = Assert.Single(reader.Logs);
        Assert.All(log.OpenBreaks.Concat(log.AcknowledgedBreaks), b => Assert.Equal((null, null, null), (b.Detail, b.AcknowledgedReason, (Guid?)b.AcknowledgedByUserId)));
        Assert.Null(Assert.Single(reader.Alerts).Detail);
        Assert.NotNull(log.AcknowledgedBreaks.Single().AcknowledgedUtc);

        var manager = AuditStatusViews.For(scope, snapshot, new Reader(Permissions.AuditRead, Permissions.AuditManage));
        var managed = Assert.Single(manager.Logs);
        Assert.Equal(("A known exception, checked.", User), (managed.AcknowledgedBreaks.Single().AcknowledgedReason, managed.AcknowledgedBreaks.Single().AcknowledgedByUserId));
        Assert.Equal("Seen.", Assert.Single(manager.Alerts).Detail);
    }

    [Fact]
    public void Only_a_custodian_of_records_is_told_how_many_entries_the_log_has()
    {
        AuditStatusView Shown(long entries, params string[] permissions) => AuditStatusViews.For(AuditIntegrityScope.Agency(Jurisdiction, Agency),
            new AuditIntegritySnapshot(Now, 1,
                [Chain(Own, Break(Own, entries - 1, acknowledged: true), Break(Own, entries)) with { SealedThrough = entries, VerifiedThrough = entries, PurgedThrough = 2 }], [], Now),
            new Reader(permissions));

        var custodian = Shown(40, Permissions.AuditRead, Permissions.RestrictedSealed);
        var log = Assert.Single(custodian.Logs);
        Assert.True(custodian.ShowsEntryNumbers);
        Assert.Equal((40L, 40L, 2L, 40L, 39L), (log.SealedThrough, log.VerifiedThrough, log.PurgedThrough, log.OpenBreaks.Single().Sequence, log.AcknowledgedBreaks.Single().Sequence));

        // Whoever holds everything else: an attempt that wrote two entries reads as one that wrote one, what the entries are of or not.
        var everythingElse = Permissions.All.Except([Permissions.RestrictedSealed]).ToArray();
        static string Text(AuditStatusView view) => System.Text.Json.JsonSerializer.Serialize(view);
        static string WithoutIds(string text) => System.Text.RegularExpressions.Regex.Replace(text, "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}", "id");
        Assert.Equal(WithoutIds(Text(Shown(41, everythingElse))), WithoutIds(Text(Shown(42, everythingElse))));
        var other = Assert.Single(Shown(42, everythingElse).Logs);
        Assert.Equal((null, null, null), (other.SealedThrough, other.VerifiedThrough, other.PurgedThrough));
        Assert.All(other.OpenBreaks.Concat(other.AcknowledgedBreaks), b => Assert.Equal((null, null), (b.Sequence, b.ThroughSequence)));
        Assert.NotNull(other.VerifiedUtc);
    }

    private sealed class Reader(params string[] permissions) : ICurrentUserContext
    {
        public Guid GetUserId() => User;
        public bool IsInRole(string role) => false;
        public bool IsDemoUser => false;
        public bool HasPermission(string permission) => permissions.Contains(permission);
    }

    [Fact]
    public void An_altered_acknowledgement_is_not_trusted_and_Super_sees_every_log_and_acknowledges_only_the_shared_ones()
    {
        var snapshot = new AuditIntegritySnapshot(Now, 1,
            [Chain(Own, Break(Own, 3, acknowledged: true, checksOut: false)), Chain(Others), Chain(Records)],
            [Alert(AuditAlertKinds.WriteFailed, Own), Alert(AuditAlertKinds.Break, Records, checksOut: false)],
            null);

        var view = AuditStatusViews.For(AuditIntegrityScope.Everything, snapshot);

        Assert.Equal([Own, Others, Records], view.Logs.Select(l => l.ChainId));
        Assert.True(view.ShowsEntryNumbers);
        Assert.All(view.Logs, l => Assert.NotNull(l.SealedThrough));
        var own = view.Logs[0];
        Assert.True(Assert.Single(own.OpenBreaks).RecordAltered);
        Assert.Empty(own.AcknowledgedBreaks);
        Assert.Empty(view.SharedLogs);
        Assert.Contains(view.Alerts, a => a.ChainId == Own && !a.Acknowledgeable);
        Assert.Contains(view.Alerts, a => a.ChainId == Records && a.Acknowledgeable && a.RecordAltered);
    }

    [Fact]
    public void An_agency_acknowledges_only_its_own_access_log_and_Super_only_the_shared_ones()
    {
        var agency = AuditIntegrityScope.Agency(Jurisdiction, Agency);
        Assert.True(agency.Acknowledges(Own));
        Assert.False(agency.Acknowledges(Others));
        Assert.False(agency.Acknowledges(Records));
        Assert.False(agency.Acknowledges(null));
        Assert.False(agency.Acknowledges(AuditChainNames.AccessSystem));
        Assert.False(AuditIntegrityScope.Everything.Acknowledges(Own));
        Assert.True(AuditIntegrityScope.Everything.Acknowledges(Records));
        Assert.True(AuditIntegrityScope.Everything.Acknowledges(AuditChainNames.AccessSystem));
        Assert.True(AuditIntegrityScope.Everything.Acknowledges("epochs"));
        Assert.True(AuditIntegrityScope.Everything.Acknowledges(null));
        // A malformed name with a third part is no agency's log.
        Assert.False(agency.Acknowledges($"records:{Jurisdiction:D}:{Agency:D}"));

        Assert.True(agency.Reads(Records));
        Assert.True(agency.Reads(AuditChainNames.RecordsSystem));
        Assert.False(agency.Reads(Others));
        Assert.False(agency.Reads($"records:{Guid.NewGuid():D}"));
    }

    [Fact]
    public async Task Each_refusal_of_an_acknowledgement_is_classified_as_the_pipeline_records_it()
    {
        async Task<Exception> Refusal(AuditAcknowledgementOutcome outcome) => await Assert.ThrowsAnyAsync<Exception>(() =>
            new AcknowledgeAuditAlertHandler(new FakeIntegrity(outcome), new NoAuditIdentifierTokenizer(), new Tenant())
                .Handle(new AcknowledgeAuditAlertCommand(Guid.NewGuid(), "Checked with the vendor."), CancellationToken.None));

        Assert.Equal(AuditOutcomes.NotFound, RequestExceptionClassifier.Classify(await Refusal(AuditAcknowledgementOutcome.NotFound)));
        Assert.Equal(AuditOutcomes.Rejected, RequestExceptionClassifier.Classify(await Refusal(AuditAcknowledgementOutcome.AlreadyAcknowledged)));
        var altered = Assert.IsType<ValidationException>(await Refusal(AuditAcknowledgementOutcome.BreakRecordAltered));
        Assert.Equal("BreakRecordAltered", Assert.Single(altered.Errors).ErrorCode);
    }

    [Fact]
    public async Task The_agency_acknowledges_in_its_own_scope_and_Super_in_everything_with_the_reason_trimmed_and_scrubbed()
    {
        var integrity = new FakeIntegrity(AuditAcknowledgementOutcome.Acknowledged);
        var done = await new AcknowledgeAuditAlertHandler(integrity, new LengthTokenizer(), new Tenant())
            .Handle(new AcknowledgeAuditAlertCommand(Guid.NewGuid(), "  Caller gave SSN 123-45-6789 by mistake; checked.  "), CancellationToken.None);

        Assert.Equal(AuditIntegrityScope.Agency(Jurisdiction, Agency), integrity.Scope);
        Assert.Equal(User, integrity.UserId);
        Assert.DoesNotContain("6789", integrity.Reason);
        Assert.StartsWith("Caller gave SSN ", integrity.Reason);
        Assert.EndsWith("checked.", integrity.Reason);
        Assert.Equal(Now, done.AcknowledgedUtc);

        await new AcknowledgeSuperAuditAlertHandler(integrity, new LengthTokenizer(), new Tenant())
            .Handle(new AcknowledgeSuperAuditAlertCommand(Guid.NewGuid(), "Checked with the vendor."), CancellationToken.None);
        Assert.Equal(AuditIntegrityScope.Everything, integrity.Scope);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   too short   ", false)]
    [InlineData("Ten chars.", true)]
    public void The_reason_is_ten_to_five_hundred_characters(string reason, bool valid)
    {
        Assert.Equal(valid, new AcknowledgeAuditAlertCommandValidator().Validate(new AcknowledgeAuditAlertCommand(Guid.NewGuid(), reason)).IsValid);
        Assert.False(new AcknowledgeAuditAlertCommandValidator().Validate(new AcknowledgeAuditAlertCommand(Guid.NewGuid(), new string('x', 501))).IsValid);
        Assert.False(new AcknowledgeSuperAuditAlertCommandValidator().Validate(new AcknowledgeSuperAuditAlertCommand(Guid.Empty, "Ten chars.")).IsValid);
    }

    [Fact]
    public async Task An_agency_verifies_at_most_once_a_minute_and_is_told_when_it_may_again()
    {
        var clock = new Clock();
        var throttle = new AuditVerificationThrottle(clock);
        var integrity = new FakeIntegrity(AuditAcknowledgementOutcome.Acknowledged);
        var handler = new VerifyAuditIntegrityHandler(integrity, new Tenant(), throttle);

        var first = await handler.Handle(new VerifyAuditIntegrityCommand(), CancellationToken.None);
        clock.Now += TimeSpan.FromSeconds(30);
        var second = await handler.Handle(new VerifyAuditIntegrityCommand(), CancellationToken.None);
        clock.Now += TimeSpan.FromSeconds(31);
        var third = await handler.Handle(new VerifyAuditIntegrityCommand(), CancellationToken.None);

        Assert.Equal([true, false, true], new[] { first.Verified, second.Verified, third.Verified });
        Assert.Equal(first.NextAllowedUtc, second.NextAllowedUtc);
        Assert.Equal(2, integrity.Verifications);
        Assert.True(throttle.TryTake(Guid.NewGuid(), out _));

        // None started (another run under way): the minute is given back.
        clock.Now += TimeSpan.FromMinutes(2);
        integrity.Verified = false;
        var busy = await handler.Handle(new VerifyAuditIntegrityCommand(), CancellationToken.None);
        integrity.Verified = true;
        var after = await handler.Handle(new VerifyAuditIntegrityCommand(), CancellationToken.None);
        Assert.Equal((false, clock.Now.UtcDateTime, true), (busy.Verified, busy.NextAllowedUtc, after.Verified));
    }

    [Theory]
    [InlineData("GetAuditStatusQuery", "Read the audit log's integrity status (GetAuditStatus).")]
    [InlineData("GetSuperAuditStatusQuery", "Read the audit log's integrity status (GetSuperAuditStatus).")]
    [InlineData("VerifyAuditIntegrityCommand", "Verified the audit log's integrity (VerifyAuditIntegrity).")]
    [InlineData("AcknowledgeAuditAlertCommand", "Acknowledged an audit alert (AcknowledgeAuditAlert).")]
    [InlineData("AcknowledgeSuperAuditAlertCommand", "Acknowledged an audit alert (AcknowledgeSuperAuditAlert).")]
    [InlineData("SetAuditSettingsCommand", "Managed the audit log (SetAuditSettings).")]
    public void Each_integrity_request_has_its_own_words(string request, string message) =>
        Assert.Equal(message, AuditMessages.For(AuditKind.AuditRead, request, [], null, AuditOutcomes.Succeeded));

    private sealed class FakeIntegrity(AuditAcknowledgementOutcome outcome) : IAuditIntegrity
    {
        public AuditIntegrityScope? Scope { get; private set; }
        public string? Reason { get; private set; }
        public Guid? UserId { get; private set; }
        public int Verifications { get; private set; }
        public bool Verified { get; set; } = true;

        public Task<AuditIntegritySnapshot> ReadAsync(AuditIntegrityScope scope, CancellationToken cancellationToken) =>
            Task.FromResult(new AuditIntegritySnapshot(Now, 1, [], [], null));

        public Task<bool> VerifyAsync(AuditIntegrityScope scope, CancellationToken cancellationToken)
        {
            Verifications++;
            return Task.FromResult(Verified);
        }

        public Task<AuditAcknowledgement> AcknowledgeAsync(
            AuditIntegrityScope scope, Guid alertId, string reason, Guid? userId, CancellationToken cancellationToken)
        {
            (Scope, Reason, UserId) = (scope, reason, userId);
            var alert = new AuditAlertState(alertId, AuditAlertKinds.Break, Own, Guid.NewGuid(), null, Now, Now, 1, Now, userId, reason, true);
            return Task.FromResult(new AuditAcknowledgement(outcome, alert));
        }
    }

    private sealed class Tenant : ITenantProvider
    {
        public Guid GetAgencyId() => Agency;
        public Guid GetJurisdictionId() => Jurisdiction;
        public Guid GetUserId() => User;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class LengthTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) => $"[{identifier}]";
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
