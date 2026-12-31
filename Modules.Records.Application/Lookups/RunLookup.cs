using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>
/// Asks the state and national files about one person, vehicle or thing (roadmap 1G.1, D1, D5): a signed-in person's act, one at a time. Its answers are read with
/// <see cref="GetLookupQuery"/>. Every property but the id and the kind is left whole out of every audit row, a refusal's included (D34).
/// </summary>
/// <param name="Id">Made by the browser, once for each filled-in form (D10): a new one when a field changes and on "Run again".</param>
/// <param name="RecordType">With <paramref name="RecordId"/>, the record it is run for (<see cref="LookupReasonRecords.Types"/>).</param>
/// <param name="Reason">Typed, where no record is the reason.</param>
/// <param name="RunForUserId">The colleague who asked for it, when they have an account in the agency.</param>
/// <param name="RunForName">The colleague of this agency who asked for it and has no account.</param>
/// <param name="RunAgainOfId">The person's own earlier lookup that this one runs again (D26).</param>
[RequiresPermission(Permissions.LookupRun)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Lookup, SubjectKey = nameof(Id))]
public sealed record RunLookupCommand(
    Guid Id,
    LookupKind Kind,
    [property: AuditRedact(AuditMask.Omit)] LookupFields Asked,
    [property: AuditRedact(AuditMask.Omit)] string? RecordType = null,
    [property: AuditRedact(AuditMask.Omit)] Guid? RecordId = null,
    [property: AuditRedact(AuditMask.Omit)] string? Reason = null,
    [property: AuditRedact(AuditMask.Omit)] Guid? RunForUserId = null,
    [property: AuditRedact(AuditMask.Omit)] string? RunForName = null,
    [property: AuditRedact(AuditMask.Omit)] Guid? RunAgainOfId = null) : IRequest<RunLookupResult>, IDailyLimitedLookup
{
    public const int ReasonMinLength = 8;
    public const int ReasonMaxLength = 500;
    public const int RunForNameMaxLength = 100;

    public override string ToString() => $"RunLookupCommand {Id} ({Kind})";
}

/// <summary>A request the demo counts by the day for each visitor (roadmap 1G.1, D31: <c>Demo:RateLimit:MaxLookupsPerDay</c>).</summary>
public interface IDailyLimitedLookup;

/// <param name="Id">The lookup's, to read its answers by.</param>
/// <param name="WaitSeconds">How long its sources are waited for.</param>
public sealed record RunLookupResult(Guid Id, int WaitSeconds);

public sealed class RunLookupValidator : AbstractValidator<RunLookupCommand>
{
    /// <summary>What an id that is none says, and one that somebody else used (D10): the same, so nothing is learned from it.</summary>
    public const string BadId = "This lookup could not be started. Close the form and open it again.";

    // A context for each read, not one injected: validators are scoped, and two commands sent at once would share it (ScopedContextHolderTests).
    public RunLookupValidator(IApplicationDbContextFactory contexts, ITenantProvider tenant, TimeProvider clock)
    {
        RuleFor(c => c.Id).NotEmpty().WithMessage(BadId);
        RuleFor(c => c.Kind).IsInEnum();
        RuleFor(c => c.Asked).NotNull();
        When(c => c.Asked is not null && Enum.IsDefined(c.Kind), () =>
            RuleFor(c => c.Asked).CustomAsync(async (asked, context, cancellationToken) =>
            {
                var rules = new LookupFieldRules(context.InstanceToValidate.Kind, clock, async (picklist, code, ct) =>
                {
                    var agencyId = tenant.GetAgencyId();
                    await using var lease = contexts.Create();
                    return await lease.Context.PicklistItems.AsNoTracking().AnyAsync(p => p.AgencyId == agencyId && p.PicklistType == picklist && p.IsActive && p.Value == code, ct);
                });
                foreach (var failure in (await rules.ValidateAsync(asked, cancellationToken)).Errors)
                    // Not the value: a validation failure is told in the answer and may be logged, and what was typed belongs in neither.
                    context.AddFailure(new ValidationFailure($"{nameof(RunLookupCommand.Asked)}.{failure.PropertyName}", failure.ErrorMessage) { ErrorCode = failure.ErrorCode });
            }));

        RuleFor(c => c.RecordType).Must(t => t is null || LookupReasonRecords.Types.Contains(t)).WithMessage("Choose a report, a case, a contact, a warrant, an evidence item or a call.");
        RuleFor(c => c.RecordId).Must((c, id) => (id is null) == (c.RecordType is null) && id != Guid.Empty).WithMessage("Choose the record the lookup is for.");
        RuleFor(c => c.Reason).Must((c, reason) => c.RecordId is null || string.IsNullOrWhiteSpace(reason)).WithMessage("Choose the record or type a reason, not both.");
        RuleFor(c => c.Reason).Must(r => string.IsNullOrWhiteSpace(r) || r.Trim().Length is >= RunLookupCommand.ReasonMinLength and <= RunLookupCommand.ReasonMaxLength)
            .WithMessage($"A typed reason has {RunLookupCommand.ReasonMinLength} to {RunLookupCommand.ReasonMaxLength} characters.");
        RuleFor(c => c.Reason).MustAsync(async (c, reason, cancellationToken) =>
            {
                if (c.RecordId is not null || !string.IsNullOrWhiteSpace(reason))
                    return true;
                await using var lease = contexts.Create();
                return !(await AgencySettings.ReadAsync(lease.Context, tenant.GetAgencyId(), cancellationToken)).IsLookupReasonRequired();
            })
            .WithMessage("Choose the record this lookup is for, or type the reason.");
        RuleFor(c => c.RunForName).Must((c, name) => c.RunForUserId is null || string.IsNullOrWhiteSpace(name)).WithMessage("Choose one person it is run for.");
        RuleFor(c => c.RunForName).Must(n => n is null || n.Trim().Length <= RunLookupCommand.RunForNameMaxLength)
            .WithMessage($"A name has up to {RunLookupCommand.RunForNameMaxLength} characters.");
    }
}

/// <summary>Carries an ask that is logged and handed over (roadmap 1G.1, D17, D25). Only <see cref="RunLookupHandler"/> uses it: a guard test holds that (D5).</summary>
public interface ILookupDesk
{
    /// <summary>Gives the ask to the connector and returns at once. What comes goes to <paramref name="lookup"/>, and how each source ended to the log.</summary>
    void Carry(HeldLookup lookup, LookupAsk ask, IInterfaceAsker asker, InterfaceSendContext context);
}

/// <remarks>
/// The order is the design (D17): the row and its audit row commit in one save; the connection is looked at once more; "handed over at" is saved; and only then is the ask given
/// to the connector, from memory. Nothing is ever sent from the table, so nothing is sent late, and nothing is tried again (D26).
/// </remarks>
public sealed class RunLookupHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IUserRoleStore accounts, LookupConnections connections, LookupHold hold, ILookupDesk desk,
    IFieldProtector protector, IAuditIdentifierTokenizer tokenizer, TimeProvider clock, ILogger<RunLookupHandler> logger)
    : IRequestHandler<RunLookupCommand, RunLookupResult>
{
    public async Task<RunLookupResult> Handle(RunLookupCommand request, CancellationToken cancellationToken)
    {
        // D5: a person, in a session of theirs, in an agency. Never a system's key, a worker, or work done for the system.
        var (me, agencyId) = (tenant.GetUserId(), tenant.GetAgencyId());
        if (SystemAccess.IsActive || me == Guid.Empty || agencyId == Guid.Empty || string.IsNullOrEmpty(user.SessionId))
            throw new UnauthorizedAccessException("Only a signed-in person can run a lookup.");
        var owner = new LookupOwner(me, user.SessionId, agencyId);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var waitSeconds = settings.EffectiveInt(ConfigurationKeys.LookupWaitSeconds);
        var again = new RunLookupResult(request.Id, waitSeconds);
        if (await IsRepeatedAsync(request.Id, owner, cancellationToken))
            return again;
        await EnsureNamedAsync(request, me, agencyId, cancellationToken);

        var now = clock.GetUtcNow().UtcDateTime;
        var asking = new LookupAsking(request.Id, tenant.GetJurisdictionId(), agencyId, me, request.Kind, LookupMessageTypes.For(request.Kind).Version,
            request.RecordType, request.RecordId, request.RunForUserId, request.RunAgainOfId, now);
        var today = InterfaceConnectionRules.AgencyToday(settings, clock);
        var record = await db.LookupOperators.AsNoTracking().SingleOrDefaultAsync(o => o.AgencyId == agencyId && o.UserId == me && o.EndedAtUtc == null, cancellationToken);
        var refusal = record?.RefusalOn(today) ?? LookupRefusal.NotAnOperator;
        if (refusal != LookupRefusal.None)
            throw await RefusedAsync(asking, refusal, cancellationToken,
                passedOn: refusal == LookupRefusal.TrainingExpired ? record?.TrainingCoversThrough : record?.CertificationEndsOn);
        if (LookupSettings.Ori(settings) is not { } ori)
            throw await RefusedAsync(asking, LookupRefusal.NoOri, cancellationToken);
        if (await connections.FindAsync(agencyId, cancellationToken) is not { } live)
            throw await RefusedAsync(asking, LookupRefusal.NotConnected, cancellationToken);
        var (limit, since) = (settings.EffectiveInt(ConfigurationKeys.LookupsPerHour), now.AddHours(-1));
        if (await db.Lookups.CountAsync(l => l.AgencyId == agencyId && l.AskedByUserId == me && l.AskedAtUtc > since && l.Refusal == LookupRefusal.None, cancellationToken) >= limit)
            throw await RefusedAsync(asking, LookupRefusal.HourlyLimit, cancellationToken, limit: limit);

        var sources = live.Asker.SourcesOf(request.Kind, settings.State);
        var held = new HeldLookup(request.Id, asking.JurisdictionId, owner, request.Kind, settings.State, now, TimeSpan.FromSeconds(waitSeconds),
            TimeSpan.FromMinutes(settings.EffectiveInt(ConfigurationKeys.LookupAnswerMinutes)), sources);
        if (!hold.TryTake(held))
        {
            // The same press twice at once: the first is on its way. Otherwise the agency's places are taken.
            if (await IsRepeatedAsync(request.Id, owner, cancellationToken))
                return again;
            throw await RefusedAsync(asking, LookupRefusal.AgencyBusy, cancellationToken);
        }

        var carried = false;
        try
        {
            var asked = request.Asked.Normalized();
            var ask = new LookupAsk(request.Id, request.Kind, asking.KindVersion, asked, ori, record!.StateUserId, record.AccessLevel, live.DeviceName);
            var lookup = await LogAsync(asking, live, ask, request, sources, cancellationToken);
            if (lookup is null)
                return await IsRepeatedAsync(request.Id, owner, cancellationToken, held) ? again : throw new LookupNotLoggedException();

            // Logged: what follows no longer hangs on the browser that asked.
            var fit = await connections.FindAsync(agencyId, CancellationToken.None);
            now = clock.GetUtcNow().UtcDateTime;
            if (fit is null || !fit.SameAs(live))
            {
                lookup.StoppedBeforeHandOver(now);
                await SaveEndedAsync(lookup.Id);
                throw LookupRefusedException.For(LookupRefusal.NotConnected);
            }
            lookup.HandOver(now);
            if (!await SavedAsync("that it was about to be handed over", CancellationToken.None))
                throw new LookupNotLoggedException();

            // The row says when it was about to go; the switch's time runs from when it does, so a slow save takes none of it.
            held.HandedOver(clock.GetUtcNow().UtcDateTime);
            carried = true;
            desk.Carry(held, ask, fit.Asker, fit.Context);
            return again;
        }
        finally
        {
            if (!carried)
                hold.Forget(held);
        }
    }

    /// <summary>
    /// The three answers to an id that was used (D10): the caller's own lookup stands as it is, and nothing is sent again; somebody else's is refused as a malformed one; and one
    /// whose first try left no row is new. An own one that was refused is refused again, in the same words, and one that was logged and never handed over was not sent: it is
    /// never said to be under way, for no answer will come.
    /// </summary>
    /// <param name="but">The place this very press holds, which is no earlier one.</param>
    private async Task<bool> IsRepeatedAsync(Guid id, LookupOwner owner, CancellationToken cancellationToken, HeldLookup? but = null)
    {
        // The id is unique across the table, whoever used it and in whatever agency, so the table is asked past its filters: for whose it is, and nothing else.
        var used = await db.Lookups.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency, QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(l => l.Id == id).Select(l => new { l.AskedByUserId, l.AgencyId, l.Refusal, l.HandedOverAtUtc }).SingleOrDefaultAsync(cancellationToken);
        // The row first: a press that is on its way holds its place until its row says that it was handed over.
        var held = hold.Find(id);
        if (held == but)
            held = null;
        if (used is null && held is null)
            return false;
        if (used is not null ? used.AskedByUserId != owner.UserId || used.AgencyId != owner.AgencyId : held!.Owner.UserId != owner.UserId || held.Owner.AgencyId != owner.AgencyId)
            throw new ValidationException([new ValidationFailure(nameof(RunLookupCommand.Id), RunLookupValidator.BadId)]);
        if (used is { Refusal: not LookupRefusal.None })
            throw LookupRefusedException.For(used.Refusal);
        return used is not { HandedOverAtUtc: null } || held is not null ? true : throw new LookupNotLoggedException();
    }

    /// <summary>The record, the colleague and the earlier lookup it names are ones this person may name. Refused as a field in error: nothing is logged but the refusal itself.</summary>
    private async Task EnsureNamedAsync(RunLookupCommand request, Guid me, Guid agencyId, CancellationToken cancellationToken)
    {
        if (request is { RecordType: { } type, RecordId: { } recordId } && !await LookupReasonRecords.SeesAsync(db, type, recordId, cancellationToken))
            throw Field(nameof(request.RecordId), "Choose a record you can open.");
        if (request.RunForUserId is { } colleague && !(await accounts.GetAgencyAccountsAsync(agencyId, cancellationToken)).Any(a => a.UserId == colleague && a.IsActive))
            throw Field(nameof(request.RunForUserId), "Choose somebody of this agency.");
        if (request.RunAgainOfId is { } earlier
            && !await db.Lookups.AnyAsync(l => l.Id == earlier && l.AgencyId == agencyId && l.AskedByUserId == me, cancellationToken))
            throw Field(nameof(request.RunAgainOfId), "The lookup to run again was not found.");

        static ValidationException Field(string name, string message) => new([new ValidationFailure(name, message)]);
    }

    /// <summary>Saves the lookup's row and, in the same save, the audit row its event becomes. Null when the id was taken meanwhile.</summary>
    private async Task<Lookup?> LogAsync(
        LookupAsking asking, LiveSwitch live, LookupAsk ask, RunLookupCommand request, IReadOnlyList<LookupSourceName> sources, CancellationToken cancellationToken)
    {
        try
        {
            var text = new LookupAskedText(ask.Asked, Text(request.Reason), Text(request.RunForName));
            var asked = await protector.ProtectAsync(text.ToBytes(), Lookup.ProtectionContext(asking.Id), cancellationToken);
            var lookup = Lookup.Ask(asking, new LookupSending(live.ConnectionId, live.ConnectorKey, ask.Ori, ask.StateUserId, live.DeviceName), asked,
                ask.Asked.Identifiers().Select(i => tokenizer.Tokenize(i.Kind, i.Value)).OfType<string>(), sources.Select(s => (s.Key, s.Name)));
            db.Lookups.Add(lookup);
            await db.SaveChangesAsync(cancellationToken);
            return lookup;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (exception is DbUpdateException && await db.Lookups.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                    .AsNoTracking().AnyAsync(l => l.Id == asking.Id, CancellationToken.None))
                return null;
            NotSaved(exception, "the lookup");
            throw new LookupNotLoggedException();
        }

        static string? Text(string? typed) => string.IsNullOrWhiteSpace(typed) ? null : typed.Trim();
    }

    /// <summary>A refusal of the handler's own is a row of the log too, without what was asked (D17).</summary>
    private async Task<Exception> RefusedAsync(
        LookupAsking asking, LookupRefusal refusal, CancellationToken cancellationToken, DateOnly? passedOn = null, int? limit = null)
    {
        db.Lookups.Add(Lookup.Refused(asking, refusal));
        return await SavedAsync("a refused lookup", cancellationToken) ? LookupRefusedException.For(refusal, passedOn, limit) : new LookupNotLoggedException();
    }

    /// <summary>A lookup stopped after it was logged ends so. If that cannot be saved, the sweep ends it: nothing was sent either way.</summary>
    private Task<bool> SaveEndedAsync(Guid id) => SavedAsync($"how lookup {id} ended", CancellationToken.None);

    private async Task<bool> SavedAsync(string what, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            NotSaved(exception, what);
            return false;
        }
    }

    // By its type alone: a database's own message may quote what it refused.
    private void NotSaved(Exception exception, string what) =>
        logger.LogError("Nothing was sent to the state system: {What} could not be saved ({ErrorType}).", what, (exception.InnerException ?? exception).GetType().Name);
}

/// <summary>The agency's settings as the lookups read them.</summary>
internal static class LookupSettings
{
    public static bool IsLookupReasonRequired(this AgencySettings settings) =>
        settings.Effective(ConfigurationKeys.LookupReasonRequired) != AttachmentSettingValues.Off;

    /// <summary>The agency's ORI, or null when it is not set or is still the example the setting shows (D8).</summary>
    public static string? Ori(AgencySettings settings) =>
        NibrsSettings.Ori(settings.Effective(ConfigurationKeys.AgencyOri)) is { } ori && !ori.EndsWith("0000000", StringComparison.Ordinal) ? ori : null;
}
