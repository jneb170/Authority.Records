using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Privileged;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Services.Audit;

/// <summary>
/// Records every call to an administration service as an <see cref="AuditKind.Admin"/> row (roadmap 1.4, D15; CJIS
/// AU-2 c (4)). The user, agency and jurisdiction management services read and write <c>AuthDbContext</c> without
/// MediatR, and refuse an out-of-agency action without saving anything, so neither the pipeline nor the account
/// interceptor would see them. Registered in their place by <see cref="AdminServiceAuditRegistration"/>, so a method
/// added later is recorded too.
/// </summary>
/// <remarks>
/// <para>What a row says:</para>
/// <list type="bullet">
/// <item>the service and method, and the arguments by name, a password given only as "provided" and an e-mail
/// address as its token (<see cref="AuditCriteria.SerializeArguments"/>);</item>
/// <item>the records the call was about (a <c>userId</c>, an agency's or jurisdiction's <c>id</c>) or returned;</item>
/// <item>the outcome: a failed <see cref="IdentityResult"/> is <c>Denied</c> for an out-of-agency or demo-account
/// refusal, <c>NotFound</c> for a missing user and <c>Rejected</c> otherwise, with its error codes; a change's
/// <c>false</c>, or a failed <c>(Success, Error)</c>, is <c>Rejected</c> unless the error says why (a read's flag is its
/// answer); a <c>null</c> read of one record is <c>NotFound</c>; an exception is classified as a MediatR request's is.</item>
/// </list>
/// <para>
/// A call of a browser session that is locked for inactivity or has ended is refused before the service runs (roadmap 1.5
/// PR 3a, D1, D5): its row is <c>Denied</c>. So is a change (any method that is not a read) when the password was not given
/// recently enough (PR 7b, D19; <see cref="PrivilegedFunctionCheck"/>): all three services change accounts, agencies or
/// jurisdictions, which are privileged functions. A call inside a MediatR request was checked by the pipeline, which that
/// request's own mark decides.
/// </para>
/// <para>
/// A method whose name starts with <c>Get</c> or <c>Is</c> is a read and fails closed when its row cannot be written
/// (D9). A call made inside a MediatR request is covered by that request's row (D4).
/// </para>
/// <para>
/// A page load reads twice, in prerender and in the circuit, so a successful read is coalesced with its twin (D18), and
/// the lookups in <see cref="ReferenceLookups"/>, which name no record and return none, are <see cref="AuditKind.Reference"/>
/// reads, recorded only when refused or failed (roadmap 1.4 PR 4c). The list is explicit, so a read added later is an
/// administrative read, always recorded, until someone decides otherwise.
/// </para>
/// </remarks>
public class AdminServiceAuditProxy<TService> : DispatchProxy where TService : class
{
    private const int MaxSubjects = 5_000;

    /// <summary>
    /// Reads about the caller's own reach, naming no other record: the roles the signed-in administrator may grant, and
    /// the agencies they may manage (their own memberships, or none for a Super), which the user page reads to build its
    /// form. They hold no criminal justice information and no one else's account, so they are
    /// <see cref="AuditKind.Reference"/> reads, as a picklist read through MediatR is (roadmap 1.4 PR 4c, by the spec).
    /// </summary>
    internal static readonly IReadOnlySet<(Type Service, string Method)> ReferenceLookups = new HashSet<(Type, string)>
    {
        (typeof(IUserManagementService), nameof(IUserManagementService.GetAvailableRolesAsync)),
        (typeof(IUserManagementService), nameof(IUserManagementService.GetManageableAgencyIdsAsync)),
    };

    private static readonly MethodInfo RecordTyped =
        typeof(AdminServiceAuditProxy<TService>).GetMethod(nameof(RecordTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly ConcurrentDictionary<MethodInfo, MethodInfo> TypedRecorders = new();

    /// <summary>"UserManagementService", from <c>IUserManagementService</c>.</summary>
    private static readonly string ServiceName = typeof(TService).Name is ['I', .. var rest] && rest.Length > 0 && char.IsUpper(rest[0])
        ? rest
        : typeof(TService).Name;

    private TService _target = null!;
    private AdminCallAuditRecorder _recorder = null!;
    private TimeProvider _clock = TimeProvider.System;
    private ISessionGate _gate = new NoSessionGate();
    private PrivilegedFunctionCheck _privileged = null!;

    /// <param name="privileged">
    /// The rule for changes (roadmap 1.5 PR 7b). Without one, a rule of the proxy's own over <paramref name="gate"/>: never none.
    /// </param>
    public static TService Create(
        TService target, AdminCallAuditRecorder recorder, TimeProvider? clock = null, ISessionGate? gate = null, PrivilegedFunctionCheck? privileged = null)
    {
        var proxy = Create<TService, AdminServiceAuditProxy<TService>>();
        var self = (AdminServiceAuditProxy<TService>)(object)proxy;
        self._target = target;
        self._recorder = recorder;
        self._clock = clock ?? TimeProvider.System;
        self._gate = gate ?? new NoSessionGate();
        self._privileged = privileged ?? new PrivilegedFunctionCheck(self._gate, new ReauthenticationUses(), self._clock);
        return proxy;
    }

    /// <summary>
    /// The call, once the caller's session passes the gate (roadmap 1.5 PR 3a, D1, D5): a locked or ended browser session is
    /// refused before the service runs, reads and changes alike, and so is a change whose password was not given recently
    /// enough (PR 7b, D19). The refusal is this call's <c>Denied</c> row.
    /// </summary>
    private async Task<T> GatedCallAsync<T>(MethodInfo method, Func<Task<T>> call)
    {
        if (!IsRead(method))
            // The services answer a refusal with their result, not an exception.
            return await _privileged.RunAsync(call, saysNo: result => Outcome(result, isRead: false, readsOneRecord: false).Outcome != AuditOutcomes.Succeeded);

        await _gate.EnsureOpenAsync();
        return await call();
    }

    /// <summary>A method that changes nothing, by its name: the rule of the class's remarks.</summary>
    private static bool IsRead(MethodInfo method) =>
        method.Name.StartsWith("Get", StringComparison.Ordinal) || method.Name.StartsWith("Is", StringComparison.Ordinal);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        args ??= [];

        if (AdminCallAuditRecorder.InsideRequest)
            return Call(targetMethod, args);

        var returns = targetMethod.ReturnType;
        if (returns.IsGenericType && returns.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var typed = TypedRecorders.GetOrAdd(targetMethod, m => RecordTyped.MakeGenericMethod(m.ReturnType.GetGenericArguments()[0]));
            return typed.Invoke(this, [targetMethod, args]);
        }

        if (returns == typeof(Task))
            return RecordAsync(targetMethod, args);

        // AdminServiceAuditProxyTests pins every method of the three services as asynchronous; a synchronous one would
        // have to block on the audit write.
        throw new NotSupportedException($"{ServiceName}.{targetMethod.Name} is not asynchronous, so it cannot be audited.");
    }

    private async Task<T> RecordTypedAsync<T>(MethodInfo method, object?[] args)
    {
        var actor = _recorder.ReadActor();
        var started = _clock.GetUtcNow().UtcDateTime;
        var watch = Stopwatch.StartNew();

        // The services save through scopes of their own, which know neither the circuit nor the request: the account
        // rows the call causes take this caller's actor and origin, and this row's correlation id.
        var correlationId = Guid.NewGuid();
        T result;
        using (_recorder.BeginCaller(actor, correlationId))
        {
            try
            {
                result = await GatedCallAsync(method, () => (Task<T>)Call(method, args)!);
            }
            catch (Exception exception)
            {
                await _recorder.RecordAsync(Describe(method, args, started, watch.Elapsed, result: null, exception)
                    with { Actor = actor, CorrelationId = correlationId });
                throw;
            }
        }

        await _recorder.RecordAsync(Describe(method, args, started, watch.Elapsed, result, exception: null)
            with { Actor = actor, CorrelationId = correlationId });
        return result;
    }

    private async Task RecordAsync(MethodInfo method, object?[] args)
    {
        var actor = _recorder.ReadActor();
        var started = _clock.GetUtcNow().UtcDateTime;
        var watch = Stopwatch.StartNew();
        var correlationId = Guid.NewGuid();
        using (_recorder.BeginCaller(actor, correlationId))
        {
            try
            {
                await GatedCallAsync(method, async () =>
                {
                    await (Task)Call(method, args)!;
                    return true;
                });
            }
            catch (Exception exception)
            {
                await _recorder.RecordAsync(Describe(method, args, started, watch.Elapsed, result: null, exception)
                    with { Actor = actor, CorrelationId = correlationId });
                throw;
            }
        }

        await _recorder.RecordAsync(Describe(method, args, started, watch.Elapsed, result: null, exception: null, hasResult: false)
            with { Actor = actor, CorrelationId = correlationId });
    }

    private object? Call(MethodInfo method, object?[] args)
    {
        try
        {
            return method.Invoke(_target, args);
        }
        catch (TargetInvocationException wrapped) when (wrapped.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(wrapped.InnerException).Throw();
            throw;
        }
    }

    private static AdminCallAudit Describe(
        MethodInfo method, object?[] args, DateTime started, TimeSpan elapsed, object? result, Exception? exception, bool hasResult = true)
    {
        var name = $"{ServiceName}.{(method.Name.EndsWith("Async", StringComparison.Ordinal) ? method.Name[..^5] : method.Name)}";
        var isRead = IsRead(method);
        var parameters = method.GetParameters();
        var arguments = parameters.Select((p, i) => (p.Name ?? $"arg{i}", i < args.Length ? args[i] : null)).ToList();

        var subjects = new List<AuditSubject>();
        var named = new HashSet<AuditSubject>();
        void Name(AuditSubject? subject)
        {
            if (subject is { } s && subjects.Count < MaxSubjects && named.Add(s))
                subjects.Add(s);
        }

        foreach (var (parameter, value) in arguments)
            Name(ArgumentSubject(parameter, value));

        int? resultCount = null;
        if (exception is null && hasResult)
        {
            if (result is not string && result is IEnumerable sequence)
            {
                var count = 0;
                foreach (var item in sequence)
                {
                    count++;
                    Name(ResultSubject(item));
                }
                resultCount = count;
            }
            else
            {
                Name(ResultSubject(result));
                if (result is ITuple { Length: 2 } created && created[0] is IdentityResult && created[1] is string userId)
                    Name(UserSubject(userId));
                // An account created with a generated password (roadmap 1.5, D14) is named by its id; the password, the
                // record's other member, never reaches the row.
                if (result is UserCreation { UserId: { } createdId })
                    Name(UserSubject(createdId));
            }
        }

        var (outcome, codes) = exception is not null
            ? (RequestExceptionClassifier.Classify(exception), (IReadOnlyList<string>?)null)
            : hasResult ? Outcome(result, isRead, isRead && ReturnsOneRecord(method)) : (AuditOutcomes.Succeeded, null);

        return new AdminCallAudit(name, isRead, arguments, subjects, outcome, started, elapsed, codes, resultCount, exception,
            IsReference: isRead && ReferenceLookups.Contains((typeof(TService), method.Name)));
    }

    /// <summary>What a call is about, from its arguments: the user, agency or jurisdiction it names.</summary>
    private static AuditSubject? ArgumentSubject(string parameter, object? value) => (parameter, value) switch
    {
        ("userId", string userId) => UserSubject(userId),
        ("id", Guid id) when typeof(TService) == typeof(IAgencyManagementService) => AuditSubject.ById(AuditSubjects.Agency, id),
        ("id", Guid id) when typeof(TService) == typeof(IJurisdictionManagementService) => AuditSubject.ById(AuditSubjects.Jurisdiction, id),
        ("jurisdictionId", Guid id) => AuditSubject.ById(AuditSubjects.Jurisdiction, id),
        _ => null,
    };

    private static AuditSubject? ResultSubject(object? item) => item switch
    {
        UserDto user => UserSubject(user.Id),
        ApplicationUser user => UserSubject(user.Id),
        Agency agency => AuditSubject.ById(AuditSubjects.Agency, agency.Id),
        Jurisdiction jurisdiction => AuditSubject.ById(AuditSubjects.Jurisdiction, jurisdiction.Id),
        _ => null,
    };

    private static AuditSubject? UserSubject(string? userId) =>
        Guid.TryParse(userId, out var id) ? AuditSubject.ById(AuditSubjects.User, id) : null;

    /// <summary>
    /// A read of one user, agency or jurisdiction, for which <c>null</c> means it was not found. Elsewhere <c>null</c>
    /// is an answer (<c>GetManageableAgencyIds</c>: no limit, for a Super).
    /// </summary>
    private static bool ReturnsOneRecord(MethodInfo method)
    {
        var returns = method.ReturnType.IsGenericType ? method.ReturnType.GetGenericArguments()[0] : typeof(void);
        return returns == typeof(UserDto) || returns == typeof(ApplicationUser) || returns == typeof(Agency) || returns == typeof(Jurisdiction);
    }

    /// <param name="readsOneRecord">A read of one record (<see cref="ReturnsOneRecord"/>), whose null is NotFound.</param>
    private static (string Outcome, IReadOnlyList<string>? Codes) Outcome(object? result, bool isRead, bool readsOneRecord)
    {
        switch (result)
        {
            case IdentityResult identity:
                return Identity(identity);
            case UserCreation creation:
                return Identity(creation.Result);
            case PasswordReset reset:
                return Identity(reset.Result);
            case ITuple { Length: 2 } pair when pair[0] is IdentityResult identity:
                return Identity(identity);
            case ITuple { Length: 2 } pair when pair[0] is bool success:
                return success ? (AuditOutcomes.Succeeded, null) : (Refusal(pair[1] as string), null);
            // A read's flag is its answer (IsDemoAccount: no), not a refusal; a change's false is one.
            case bool success when !isRead:
                return (success ? AuditOutcomes.Succeeded : AuditOutcomes.Rejected, null);
            case null when readsOneRecord:
                return (AuditOutcomes.NotFound, null);
            default:
                return (AuditOutcomes.Succeeded, null);
        }
    }

    private static (string, IReadOnlyList<string>?) Identity(IdentityResult result)
    {
        if (result.Succeeded)
            return (AuditOutcomes.Succeeded, null);

        // Codes only: an Identity description can quote what was typed ("Username 'x' is already taken").
        var codes = result.Errors.Select(e => e.Code).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
        if (result.Errors.Any(e => e.Code is "OutsideAgency" or "DemoAccount"))
            return (AuditOutcomes.Denied, codes);
        if (result.Errors.Any(e => string.Equals(e.Description, "User not found.", StringComparison.Ordinal)))
            return (AuditOutcomes.NotFound, codes);
        return (AuditOutcomes.Rejected, codes);
    }

    private static string Refusal(string? error) =>
        string.Equals(error, UserManagementService.OutsideYourAgencies, StringComparison.Ordinal) ? AuditOutcomes.Denied
        : error is not null && error.Contains("not found", StringComparison.OrdinalIgnoreCase) ? AuditOutcomes.NotFound
        : AuditOutcomes.Rejected;
}

/// <summary>Registers an administration service behind its recording proxy (D15).</summary>
public static class AdminServiceAuditRegistration
{
    public static IServiceCollection AddAuditedAdminService<TService, TImplementation>(this IServiceCollection services)
        where TService : class
        where TImplementation : class, TService
    {
        services.TryAddScoped<AdminCallAuditRecorder>();
        services.AddScoped<TImplementation>();
        services.AddScoped<TService>(sp => AdminServiceAuditProxy<TService>.Create(
            sp.GetRequiredService<TImplementation>(),
            sp.GetRequiredService<AdminCallAuditRecorder>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<ISessionGate>(),
            sp.GetService<PrivilegedFunctionCheck>()));
        return services;
    }
}
