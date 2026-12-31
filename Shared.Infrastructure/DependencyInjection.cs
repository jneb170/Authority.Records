using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Services;
using Modules.Records.Infrastructure.Services;
using MediatR;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Jurisdiction;
using Shared.Infrastructure.Locks;
using Shared.Infrastructure.Attachments;
using Shared.Infrastructure.Mugshots;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Arrests;
using Shared.Infrastructure.Citations;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Persistence;
using System;
using Shared.Infrastructure.Interfaces;

namespace Shared.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // -------------------------------------------------------
        // Database
        // -------------------------------------------------------

        services.AddScoped<AuditInterceptor>();

        // Roadmap 1G.0 (D1): the interface engine's connectors and their registry. The host switch for real traffic
        // (Interfaces:LiveTraffic, D5) is bound by the UI host; unbound, it is off.
        services.AddInterfaceConnectors();

        // Roadmap 1.4 PR 5: every audit row is MAC'd as it is saved, with the installation's key ring (kept in the
        // accounts database, protected by Data Protection), and a sealer chains the rows in the background.
        services.AddDataProtection();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<Audit.Integrity.AuditKeyRing>();
        services.AddAuditIdentifierTokens();
        services.AddSingleton<Audit.Integrity.AuditSealSignal>();
        services.AddSingleton<Audit.Integrity.AuditRowMacInterceptor>();
        services.AddSingleton<Audit.Integrity.AuditEpochService>();
        services.AddSingleton<Audit.Integrity.AuditBreakReporter>();
        services.AddSingleton<Audit.Integrity.AuditChainSealer>();
        services.AddSingleton<Audit.Integrity.AuditChainVerifier>();
        services.AddHostedService<Audit.Integrity.AuditChainSealerService>();
        services.AddHostedService<Audit.Integrity.AuditVerificationService>();
        // Roadmap 1.4 PR 5d: access entries older than their agency's retention are removed daily, behind a checkpoint.
        services.AddSingleton<Audit.Integrity.AuditRetention>();
        services.AddHostedService<Audit.Integrity.AuditRetentionService>();
        // Roadmap 1.20 PR 9: the content of entries about a record that is gone, replaced by a backed tombstone.
        services.AddSingleton<Modules.Records.Application.Abstractions.Audit.IAuditTombstones, Audit.Integrity.AuditTombstoner>();
        // Roadmap 1.11, D21: the chain-of-custody print is checked against the audit trail with 1.4's keys and the custody key.
        services.Replace(ServiceDescriptor.Singleton<Modules.Records.Application.Abstractions.Audit.IEvidenceChainVerification, Audit.Integrity.EvidenceChainVerifier>());
        // Roadmap 1.4 PR 5e: alerts (a failed write, the sealer behind, a break, a key that cannot be read, the verifier
        // overdue) in the accounts database, posted to Audit:AlertWebhookUrl when the host sets one; the status, on-demand
        // verification and acknowledgement the audit requests use.
        services.AddSingleton<Audit.Integrity.AuditAlertBook>();
        services.AddSingleton<Audit.Integrity.AuditAlertWebhook>();
        services.AddSingleton<Audit.Integrity.AuditAlertMonitor>();
        services.AddHostedService<Audit.Integrity.AuditAlertService>();
        // Roadmap 1.6 D13 (a), (c), built by 1G.0 PR 2 (D30): the field key ring (accounts database, keys wrapped by Data
        // Protection, none configured by the host) and the protector that encrypts interface message content with it.
        services.AddSingleton<Security.FieldKeyRing>();
        services.AddSingleton<Modules.Records.Application.Abstractions.IFieldProtector, Security.FieldProtector>();
        // Roadmap 1G.1 (D5, D17): what gives a lookup to the state's switch, for the one handler that may ask. The host adds LookupSweeper beside it.
        services.AddSingleton<Lookups.LookupDesk>();
        services.AddSingleton<Modules.Records.Application.Lookups.ILookupDesk>(sp => sp.GetRequiredService<Lookups.LookupDesk>());
        services.AddHttpClient(Audit.Integrity.AuditAlertWebhook.ClientName, client => client.Timeout = TimeSpan.FromSeconds(5))
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false });
        services.Replace(ServiceDescriptor.Scoped<Modules.Records.Application.Abstractions.Audit.IAuditIntegrity, Audit.Integrity.AuditIntegrityService>());
        // Roadmap 1.3, D22 (#505): refused attempts at restricted records are decided and recorded after their answer.
        services.AddHostedService<Audit.RestrictedRefusalService>();
        // Roadmap 1.20 PR 4b (D29, D31): the only code that deletes a record for good, its journal outside the records database,
        // and what is left to do once the transaction is committed (the files, the journal's completion).
        services.Configure<CourtOrderRegister.CourtOrderOptions>(configuration.GetSection(CourtOrderRegister.CourtOrderOptions.SectionName));
        services.AddSingleton<ICourtOrderHostFacts, CourtOrderRegister.CourtOrderHostFacts>();
        services.AddSingleton<CourtOrderRegister.ICourtOrderJournalStore, CourtOrderRegister.CourtOrderJournalFileStore>();
        services.AddSingleton<CourtOrderRegister.CourtOrderAfterCommit>();
        services.AddSingleton<ICourtOrderExecutor, CourtOrderRegister.CourtOrderExecutor>();
        // Roadmap 1.17 PR 6b (D20): the only code that takes away what an expired field contact says, once its disposal is confirmed.
        services.AddSingleton<IFieldContactRemoval, FieldContacts.FieldContactRemoval>();
        // PR 4c: what a restored backup brought back is removed again or hidden, at start-up and in each maintenance window.
        services.AddSingleton<CourtOrderRegister.CourtOrderRestoreStatus>();
        services.AddSingleton<CourtOrderRegister.CourtOrderRestoreCheck>();
        services.AddHostedService<CourtOrderRegister.CourtOrderAfterCommitService>();

        var dbProvider = DatabaseProviderResolver.Resolve(configuration);

        services.AddDbContext<AppDbContext>((sp, options) =>
        {
            var auditInterceptor = sp.GetRequiredService<AuditInterceptor>();
            ConfigureProvider(options, dbProvider, isAuth: false, configuration);
            options.AddInterceptors(auditInterceptor, sp.GetRequiredService<Audit.Integrity.AuditRowMacInterceptor>());
        }, ServiceLifetime.Transient);

        // Roadmap 1.4, D14: every change saved to the accounts database is an Account audit row, whichever service
        // made it. The interceptor resolves what it needs when a save happens, so building it here asks for nothing.
        services.AddScoped<AccountAuditInterceptor>();
        // Before it, so its interceptor comes first: a role taken away stops without waiting for the audit row to be written.
        services.AddUserAgencyRoles();
        services.AddDbContext<AuthDbContext>((sp, options) =>
        {
            ConfigureProvider(options, dbProvider, isAuth: true, configuration);
            options.AddInterceptors(sp.GetRequiredService<AccountAuditInterceptor>());
        });

        // Expose DbContext through abstraction — transient so each MediatR handler gets
        // its own instance, preventing Blazor Server circuit-scope concurrency conflicts.
        // Short-lived contexts for scoped services that look something up on every call (the
        // agency time zone, record lock state). Created and disposed per lookup, so they don't
        // pile up in the circuit-long scope the way resolved transient contexts do.
        // Both ask the scope's shared save first (roadmap 4.13, E20): while the request that starts a report has one
        // open, the commands it sends and their checks share its context and transaction. Nowhere else is one open.
        services.AddSharedSaveScope();

        // -------------------------------------------------------
        // Multi-Tenancy
        // -------------------------------------------------------

        services.AddScoped<ITenantProvider, HttpTenantProvider>();
        services.AddScoped<Modules.Records.Application.Abstractions.ICurrentUserContext, HttpCurrentUserContext>();

        // -------------------------------------------------------
        // Domain Event Dispatching
        // -------------------------------------------------------

        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();

        // Roadmap 1.4: access rows go through a context of their own, never the request's.
        // A row that cannot be written opens an alert (roadmap 1.4 PR 5e, CJIS AU-5) and is reported to its caller as before.
        services.AddScoped<Audit.AppDbContextAuditWriter>();
        services.Replace(ServiceDescriptor.Scoped<Modules.Records.Application.Abstractions.Audit.IAuditWriter, Audit.Integrity.AlertingAuditWriter>());
        // Note: AuditTrail entries are written directly in AppDbContext.SaveChangesAsync
        // alongside OutboxMessages, so they are in the same transaction. A MediatR
        // INotificationHandler<IDomainEvent> cannot work because MediatR dispatches by
        // concrete type, not interface.


        // -------------------------------------------------------
        // Lock Expiration Cleanup (On-Demand)
        // -------------------------------------------------------
        services.Configure<LockCleanupOptions>(configuration.GetSection("LockCleanup"));
        services.AddSingleton<LockCleanupService>();

        // -------------------------------------------------------
        // Background Service resilience
        // -------------------------------------------------------
        // Defense-in-depth: never let an unhandled exception in a hosted background
        // service tear down the whole host. The default (StopHost) crashed the web host
        // into a cold-start loop during the SQLite cutover when the outbox processor's
        // AppDbContext could not reach the database. Each service still logs and recovers
        // on its own; this is the backstop for anything that slips through.
        services.Configure<HostOptions>(options =>
            options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);

        // -------------------------------------------------------
        // Outbox Message Processing (Background Service)
        // -------------------------------------------------------
        services.TryAddSingleton<OutboxProcessorStatus>();
        services.AddSingleton<OutboxProcessor>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxProcessor>());

        // Logs a record whose stored time zone this host does not know (#134); the domain cannot log.
        services.AddHostedService<Persistence.RecordTimeZoneLogging>();

        // -------------------------------------------------------
        // Application Maintenance (Startup / Idle-triggered)
        // -------------------------------------------------------
        services.Configure<ApplicationMaintenanceOptions>(configuration.GetSection("ApplicationMaintenance"));
        services.AddSingleton<IApplicationActivityTracker, ApplicationActivityTracker>();
        services.AddSingleton<ApplicationMaintenanceCoordinator>();
        // Record restrictions recomputed by the read-model rebuild (roadmap 1.3).
        services.AddTransient<Modules.Records.Application.Abstractions.IRecordRestrictionMaintenance, Persistence.RecordRestrictionMaintenance>();

        // -------------------------------------------------------
        // Outbox Message Cleanup (Background Service)
        // -------------------------------------------------------
        services.AddOptions<OutboxCleanupOptions>()
            .Bind(configuration.GetSection("OutboxCleanup"))
            .Validate(o => o.RetentionPeriod >= TimeSpan.FromDays(1) && o.RetentionPeriod <= TimeSpan.FromDays(365),
                "OutboxCleanup:RetentionPeriod must be a time span from 1.00:00:00 to 365.00:00:00, such as 7.00:00:00 for 7 days.")
            .Validate(o => o.ExecutionInterval >= TimeSpan.FromMinutes(1) && o.ExecutionInterval <= TimeSpan.FromDays(1),
                "OutboxCleanup:ExecutionInterval must be a time span from 00:01:00 to 1.00:00:00, such as 06:00:00 for 6 hours.")
            .ValidateOnStart();
        services.AddScoped<OutboxCleanupProcessor>();
        services.AddHostedService<OutboxCleanupService>();
        services.AddScoped<DeadLetterQueueWriter>();

        // -------------------------------------------------------
        // Domain Services / Repositories
        // -------------------------------------------------------
        services.AddSingleton<Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes.IDpsOffenseCodeFileReader, Charges.DpsOffenseCodeWorkbookReader>();
        services.AddSingleton<Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping.IDpsNibrsMappingFileReader, Charges.DpsNibrsMappingWorkbookReader>();

        services.AddScoped<IJurisdictionRulesService, JurisdictionRulesService>();
        services.AddScoped<IJurisdictionConfigurationRepository, JurisdictionConfigurationRepository>();

        // -------------------------------------------------------
        // Register Close Policies per Aggregate
        // -------------------------------------------------------
        // The arrest and citation close policies below read the agency zone, and the arrest and citation
        // validators read the agency's wall clock. AddApplication() registers both too; registering them
        // here as well means a host that calls AddInfrastructure() alone can still close an arrest or
        // citation (decided in #196). TryAdd, so whichever runs first wins and neither replaces the other.
        services.TryAddScoped<IAgencyTimeZoneProvider, Modules.Records.Application.Common.AgencyTimeZoneProvider>();
        services.TryAddScoped<ILocalTimeEntryPolicyProvider, Modules.Records.Application.Common.LocalTimeEntryPolicyProvider>();
        services.TryAddScoped<IAgencyWallClock, Modules.Records.Application.Common.AgencyWallClock>();

        services.AddScoped<IClosePolicy<Incident>>(sp =>
        {
            var jurisdictionRules = sp.GetRequiredService<IJurisdictionRulesService>();

            var policies = new IClosePolicy<Incident>[]
            {
                new IncidentClosePolicy(jurisdictionRules)
                //,new IncidentRequiredFieldsClosePolicy()
                //,new IncidentChildAggregateClosePolicy()
            };

            return new CompositeClosePolicy<Incident>(policies);
        });

        services.AddScoped<IClosePolicy<Arrest>>(sp =>
        {
            var jurisdictionRules = sp.GetRequiredService<IJurisdictionRulesService>();

            var policies = new IClosePolicy<Arrest>[]
            {
                new ArrestClosePolicy(jurisdictionRules, sp.GetRequiredService<IAgencyTimeZoneProvider>())
                //,new ArrestRequiredFieldsClosePolicy()
            };

            return new CompositeClosePolicy<Arrest>(policies);
        });

        services.AddScoped<IClosePolicy<Citation>>(sp =>
        {
            var jurisdictionRules = sp.GetRequiredService<IJurisdictionRulesService>();

            var policies = new IClosePolicy<Citation>[]
            {
                new CitationClosePolicy(jurisdictionRules, sp.GetRequiredService<IAgencyTimeZoneProvider>())
                //,new CitationRequiredFieldsClosePolicy()
            };

            return new CompositeClosePolicy<Citation>(policies);
        });

        // -------------------------------------------------------
        // Register Lifecycle Policies per Aggregate
        // -------------------------------------------------------
        services.AddScoped<ILifecyclePolicy<Incident>>(sp =>
        {
            var closePolicy = sp.GetRequiredService<IClosePolicy<Incident>>();
            return new DefaultLifecyclePolicy<Incident>(closePolicy);
            // Or new IncidentLifecyclePolicy(closePolicy) if we want to use the extension hook
        });

        services.AddScoped<ILifecyclePolicy<Arrest>>(sp =>
        {
            var closePolicy = sp.GetRequiredService<IClosePolicy<Arrest>>();
            return new DefaultLifecyclePolicy<Arrest>(closePolicy);
            // Or new ArrestLifecyclePolicy(closePolicy) if we want to use the extension hook
        });

        services.AddScoped<ILifecyclePolicy<Citation>>(sp =>
        {
            var closePolicy = sp.GetRequiredService<IClosePolicy<Citation>>();
            return new DefaultLifecyclePolicy<Citation>(closePolicy);
            // Or new CitationLifecyclePolicy(closePolicy) if we want to use the extension hook
        });


        // -------------------------------------------------------
        // Identity / Modification Context
        // -------------------------------------------------------
        services.AddRecordsIdentity();
        // A session's limit is the strictest of its account's agencies' settings (roadmap 1.5, D8).
        services.Replace(ServiceDescriptor.Singleton<ISessionLimits, AgencySessionLimits>());
        // A password's minimum length is its account's primary agency's setting (roadmap 1.5 PR 6a, D8).
        services.Replace(ServiceDescriptor.Singleton<IAccountRules, AgencyAccountRules>());
        services.Configure<SignInSecurityOptions>(configuration.GetSection(SignInSecurityOptions.SectionName));

        services.AddScoped<IModificationContext>(sp =>
        {
            var provider = sp.GetRequiredService<ITenantProvider>();
            Guid userId;
            try   { userId = provider.GetUserId(); }
            catch { userId = Guid.Empty; }           // Background service — no HTTP user
            return new UserModificationContext(userId);
        });

        // -------------------------------------------------------
        // User Lookup (display names for audit info)
        // -------------------------------------------------------
        services.AddScoped<IUserLookupService, UserLookupService>();
        services.AddScoped<IAgencyNameLookup, AgencyNameLookup>();
        services.AddScoped<IAgencyDirectory, AgencyDirectory>();
        services.AddScoped<ICaseAssigneeDirectory, CaseAssigneeDirectory>();
        services.AddScoped<IUserRecordAccess, UserRecordAccess>();
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IRecordsCustodians, RecordsCustodians>();
        services.AddScoped<IUserRoleStore, UserRoleStore>();
        services.AddScoped<IAccountLockouts, AccountLockouts>();
        services.AddScoped<IRoleAssignments, RoleAssignments>();
        services.AddScoped<IUserAffiliations, UserAffiliations>();
        services.Replace(ServiceDescriptor.Scoped<IAccessChangeLock, AccessChangeLock>());
        // Roadmap 1.6 (D32): the maintenance notice for every agency, in the accounts database.
        services.AddScoped<IInstallationNoticeStore, InstallationNoticeStore>();
        DemoVisits.DemoVisitRegistration.AddDemoVisitLog(services);
        services.AddScoped<IDemoAccountDirectory, DemoAccountDirectory>();
        services.Configure<MugshotStorageOptions>(configuration.GetSection(MugshotStorageOptions.SectionName));
        services.AddScoped<IMugshotStorageService, LocalMugshotStorageService>();

        // Attachments' files (roadmap 1.8, D14, D18, D20 with A6): the disk store, the upload buffer beside it on the
        // same volume, its start-up clean-up, and the scanner hook (none until 1.6I). The host refuses to start with an
        // upload limit out of range or a scanner it does not know.
        services.AddOptions<RecordFileStoreOptions>()
            .Bind(configuration.GetSection(RecordFileStoreOptions.SectionName))
            .Validate(RecordFileStoreOptions.HasKnownScanner,
                $"{RecordFileStoreOptions.SectionName}:Scanner names no scanner this build has; leave it empty (or None) to run without one.")
            .ValidateOnStart();
        services.AddOptions<AttachmentUploadOptions>()
            .Bind(configuration.GetSection(AttachmentUploadOptions.SectionName))
            .Validate(AttachmentUploadOptions.IsValid,
                $"{AttachmentUploadOptions.SectionName}:MaxUploadMegabytes must be 1 to "
                + $"{AttachmentUploadOptions.MaxUploadMegabytesCeiling}, MaxConcurrentUploads 1 to "
                + $"{AttachmentUploadOptions.MaxConcurrentUploadsCeiling}, and UploadTimeoutSeconds 1 to "
                + $"{AttachmentUploadOptions.UploadTimeoutSecondsCeiling}.")
            .ValidateOnStart();
        services.AddSingleton<RecordFileStorePaths>();
        services.AddSingleton<IRecordFileStore, LocalRecordFileStore>();
        services.AddSingleton<IAttachmentUploadBuffer, LocalAttachmentUploadBuffer>();
        services.AddSingleton<IOutputBuffer>(sp => new LocalOutputBuffer(sp.GetRequiredService<RecordFileStorePaths>()));
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
        services.AddHostedService<AttachmentIncomingCleanup>();

        // -------------------------------------------------------
        // Arrest Repository
        // -------------------------------------------------------
        services.AddScoped<IArrestRepository, EfArrestRepository>();
        services.AddScoped<ICitationRepository, EfCitationRepository>();

        // -------------------------------------------------------
        // Domain Services
        // -------------------------------------------------------
        services.AddScoped<IncidentCloseDomainService>();
        // -------------------------------------------------------
        // Aggregates are created via Application Layer / Factories
        // -------------------------------------------------------
        services.AddScoped<IncidentFactory>();
        services.AddScoped<ArrestFactory>();


        // -------------------------------------------------------
        // Scan Domain Assembly for types implementing IDomainEvent.  
        // -------------------------------------------------------
        //Production will only scan Domain assembly, but in tests
        //  we may have test-specific events defined in the test
        //  assembly, so we can register those as well if needed
        services.AddSingleton(sp =>
            new DomainEventTypeRegistry(
                typeof(IDomainEvent).Assembly
            ));


        return services;
    }

    /// <summary>
    /// Registers <see cref="IApplicationDbContext"/> (transient: a new <see cref="AppDbContext"/> for each handler) and
    /// <see cref="IApplicationDbContextFactory"/> so that both hand out the scope's shared context while a shared save is
    /// open in it (<see cref="ISharedSaveScope"/>, roadmap 4.13, E20), and the scope itself. Call it after
    /// <see cref="AppDbContext"/> is registered; a test host that registers its own context calls it too, to get the
    /// host's wiring.
    /// </summary>
    public static IServiceCollection AddSharedSaveScope(this IServiceCollection services)
    {
        services.AddScoped<SharedSaveScope>();
        services.Replace(ServiceDescriptor.Scoped<ISharedSaveScope>(sp => sp.GetRequiredService<SharedSaveScope>()));
        services.Replace(ServiceDescriptor.Transient<IApplicationDbContext>(sp =>
            sp.GetRequiredService<SharedSaveScope>().Current ?? sp.GetRequiredService<AppDbContext>()));
        services.Replace(ServiceDescriptor.Scoped<IApplicationDbContextFactory, SharedAwareAppDbContextFactory>());
        return services;
    }

    /// <summary>
    /// Roadmap 1.4 PR 5b: the identifier key, the user-name key that no lookup holds, the tokenizer that uses them in place
    /// of the keyless one, and the investigator's lookup; and the custody key of evidence custody events' digests (roadmap
    /// 1.11, D21), which <see cref="AppDbContext"/> needs to save a custody event. Needs Data Protection, configuration and the
    /// accounts database.
    /// </summary>
    public static IServiceCollection AddAuditIdentifierTokens(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<Audit.Integrity.AuditIdentifierKeyRing>();
        services.TryAddSingleton<Audit.Integrity.AuditUserNameKeyRing>();
        services.TryAddSingleton<Audit.Integrity.AuditCustodyKeyRing>();
        services.TryAddSingleton<Audit.Integrity.AuditIdentifierTokenizer>();
        services.Replace(ServiceDescriptor.Singleton<Modules.Records.Application.Abstractions.Audit.IAuditIdentifierTokenizer>(
            sp => sp.GetRequiredService<Audit.Integrity.AuditIdentifierTokenizer>()));
        services.TryAddSingleton<Modules.Records.Application.Abstractions.Audit.IAuditIdentifierTokenLookup,
            Audit.Integrity.AuditIdentifierTokenLookup>();
        return services;
    }

    /// <summary>
    /// Roadmap 1.3R, R12 and R15: who holds a role in an agency, read once per account. The interceptor that drops what was read
    /// goes on the accounts context here, beside the cache, so no host can have the one without the other. Interceptors run in the
    /// order they are registered. A second call does nothing.
    /// </summary>
    private static void AddUserAgencyRoles(this IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(UserAgencyRoleCacheInterceptor)))
            return;
        services.AddSingleton<UserAgencyRoleCache>();
        services.AddSingleton<UserAgencyRoleCacheInterceptor>();
        services.ConfigureDbContext<AuthDbContext>((sp, options) =>
            options.AddInterceptors(sp.GetRequiredService<UserAgencyRoleCacheInterceptor>()));
        services.Replace(ServiceDescriptor.Scoped<IUserAgencyRoles, UserAgencyRoles>());
    }

    /// <summary>
    /// Registers ASP.NET Core Identity (users, roles, sign-in) and the application cookie.
    /// Requires <see cref="AuthDbContext"/> to be registered. Called by
    /// <see cref="AddInfrastructure"/>; public so integration tests can wire the same stack.
    /// </summary>
    public static IServiceCollection AddRecordsIdentity(this IServiceCollection services)
    {
        services.AddUserAgencyRoles();

        services.AddIdentityCore<ApplicationUser>(options =>
            {
                // Roadmap 1.5 PR 6a (D13; CJIS IA-5(1)(a)): no composition rules. RecordsPasswordValidator, which replaces
                // Identity's validator below, applies the primary agency's minimum and takes RequiredLength as the floor
                // no account goes below, a demo account included.
                options.Password.RequiredLength = ConfigurationKeys.MinPasswordMinimumLength;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredUniqueChars = 1;

                // Routes sign-in through ActiveUserConfirmation so deactivated users
                // (ApplicationUser.IsActive == false) are refused.
                options.SignIn.RequireConfirmedAccount = true;

                // Lockout (CJIS AC-7). Applies to password and second-factor attempts alike.
                // The limit and duration come from SignInSecurityOptions, applied below.
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AuthDbContext>()
            .AddSignInManager<AuditingSignInManager>()
            .AddUserManager<AuditingUserManager>()
            .AddDefaultTokenProviders()
            // Roadmap 1.5 PR 5a (D12): an authenticator code works once. In place of Identity's own under the same name, so
            // every check of a code (UserManager.VerifyTwoFactorTokenAsync) goes through it.
            .AddTokenProvider<RecordsAuthenticatorTokenProvider>(TokenOptions.DefaultAuthenticatorProvider)
            .AddClaimsPrincipalFactory<RecordsUserClaimsPrincipalFactory>()
            .AddUserConfirmation<ActiveUserConfirmation>();

        services.TryAddKeyedSingleton(RecordsAuthenticatorTokenProvider.ClockKey, TimeProvider.System);

        // Roadmap 1.5 PR 6a (D13): the password rules, the only password validator, so a refusal carries one reason per rule
        // with the length that applies. The account rules are the catalog's defaults here; a host with a records database
        // reads the agencies' settings instead (AddInfrastructure). The bundled list is read once per process.
        services.Replace(ServiceDescriptor.Singleton<ILookupNormalizer, AccountNameNormalizer>());
        services.RemoveAll<IPasswordValidator<ApplicationUser>>();
        services.AddScoped<IPasswordValidator<ApplicationUser>, RecordsPasswordValidator>();
        services.TryAddSingleton<IAccountRules, DefaultAccountRules>();
        services.TryAddSingleton(_ => Identity.BannedPasswords.BannedPasswordList.Instance);
        services.TryAddSingleton<PwnedPasswordsRangeCheck>();
        services.AddOptions<Modules.Records.Application.Abstractions.DemoModeOptions>();
        services.AddHttpClient(PwnedPasswordsRangeCheck.ClientName, client =>
            {
                client.Timeout = PwnedPasswordsRangeCheck.Timeout;
                client.MaxResponseContentBufferSize = PwnedPasswordsRangeCheck.MaxResponseBytes;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false })
            // The request's address holds five hex characters of a new password's SHA-1: not written to the log.
            .RemoveAllLoggers();

        // Roadmap 1.4: every sign-in outcome is an audit row. The writer and origin come from AddApplication and the host.
        services.AddScoped<SignInAuditRecorder>();

        // Roadmap 1.5 (D1): the server's record of each session, which every request and open circuit is checked against.
        // A host with a records database replaces the limits with the agencies' settings (AddInfrastructure).
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISessionStore, SessionStore>();
        services.TryAddSingleton<ISessionLimits, DefaultSessionLimits>();
        services.AddScoped<SessionValidator>();
        // Roadmap 1.5 PR 3a: every MediatR request and management-service call of a browser session is checked against its
        // row (locked or ended is refused), and the one rule for unlocking and re-authenticating.
        services.Replace(ServiceDescriptor.Scoped<Modules.Records.Application.Abstractions.ISessionGate, SessionGate>());
        services.AddScoped<SessionReauthenticator>();
        // Roadmap 1.5 (D14): a password that signs in, compared again with the banned list and with the agency's oldest age.
        services.AddScoped<PasswordRecheck>();
        // Roadmap 1.5 (D15): a user's own password change, for /account/set-password.
        services.AddScoped<OwnPasswordChange>();
        // Classic B0 (D4 to D8): the agency each signed-in request works in, and the one way to change it.
        services.AddScoped<ActiveAgencySwitcher>();
        // Antiforgery tokens are bound to the session, not only the user (D22).
        services.Replace(ServiceDescriptor.Singleton<
            Microsoft.AspNetCore.Antiforgery.IAntiforgeryAdditionalDataProvider, SessionAntiforgeryData>());
        // A host that wires Identity alone records identifiers as "provided"; AddInfrastructure has already registered the
        // keyed tokenizer (AddAuditIdentifierTokens), which this leaves in place.
        services.TryAddSingleton<Modules.Records.Application.Abstractions.Audit.IAuditIdentifierTokenizer,
            Modules.Records.Application.Abstractions.Audit.NoAuditIdentifierTokenizer>();
        services.TryAddScoped<Modules.Records.Application.Abstractions.Audit.IAuditOrigin>(
            _ => Modules.Records.Application.Abstractions.Audit.SystemAuditOrigin.Instance);

        services.AddOptions<SignInSecurityOptions>();
        services.AddOptions<IdentityOptions>()
            .Configure<Microsoft.Extensions.Options.IOptions<SignInSecurityOptions>, IServiceProvider>((options, security, services) =>
            {
                // Values looser than CJIS AC-7 are ignored outside Development (roadmap 1.5 PR 7a, D18).
                (options.Lockout.MaxFailedAccessAttempts, options.Lockout.DefaultLockoutTimeSpan) = SignInHostSettings.Lockout(
                    security.Value, SignInHostSettings.HoldsLockout(services.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>()));
            });

        // Roadmap 1.5 PR 7a (D17): the limits on wrong passwords and codes from one place, for the pages and endpoints that check them.
        services.TryAddSingleton<SignInThrottle>();
        // And the lockout's count kept whole when they come at the same moment (AC-7), whatever the address.
        services.TryAddSingleton<AccountCheckGate>();

        // Re-check authenticated cookies against the user store so deactivation (which
        // rotates the security stamp) ends existing sessions within ValidationInterval.
        services.Replace(ServiceDescriptor.Scoped<ISecurityStampValidator, ActiveUserSecurityStampValidator>());
        services.Configure<SecurityStampValidatorOptions>(options =>
        {
            options.ValidationInterval = ActiveUserSecurityStampValidator.ValidationInterval;

            // The validator rebuilds the principal from the user store, which drops the "amr"
            // claim SignInManager added when the user passed a second factor. Carry it over, or
            // MFA-enforced sessions would be sent back to enrollment after the first re-check.
            options.OnRefreshingPrincipal = context =>
            {
                var identity = context.NewPrincipal?.Identities.FirstOrDefault();
                if (identity is not null && SignInSecurityOptions.IsMultiFactorSession(context.CurrentPrincipal)
                    && !SignInSecurityOptions.IsMultiFactorSession(context.NewPrincipal))
                {
                    identity.AddClaim(new System.Security.Claims.Claim(
                        SignInSecurityOptions.AmrClaimType, SignInSecurityOptions.MfaAmrValue));
                }

                // The session's id (roadmap 1.4, D16) lives as long as the session, not one re-check. A session without
                // one is not given one: the server holds no record of it, and it is refused (roadmap 1.5, D2).
                const string sid = Modules.Records.Application.Abstractions.Audit.AuditClaims.SessionId;
                if (identity is not null && identity.FindFirst(sid) is null
                    && context.CurrentPrincipal?.FindFirst(sid)?.Value is { } sessionId)
                {
                    identity.AddClaim(new System.Security.Claims.Claim(sid, sessionId));
                }
                return Task.CompletedTask;
            };
        });

        services.AddAuthentication(options =>
            {
                options.DefaultScheme = IdentityConstants.ApplicationScheme;
                options.DefaultSignInScheme = IdentityConstants.ApplicationScheme;
            })
            // Registers all Identity cookie schemes, not just the application cookie: on a
            // failed stamp check SecurityStampValidator signs out the two-factor schemes too,
            // which throws if they are missing. The application cookie's OnValidatePrincipal
            // is wired to SecurityStampValidator.ValidatePrincipalAsync by default.
            .AddIdentityCookies(cookies => cookies.ApplicationCookie!.Configure(options =>
            {
                options.LoginPath = "/account/login";
                options.LogoutPath = "/account/logout";
                options.AccessDeniedPath = "/account/access-denied";
                // Roadmap 1.5 (D3): the ticket does not slide and lasts 12 hours, a backstop only. The session's row decides
                // how long a session lasts (its absolute limit, D6) and when it locks (D5).
                options.SlidingExpiration = false;
                options.ExpireTimeSpan = TimeSpan.FromHours(ConfigurationKeys.MaxSessionAbsoluteLimitHours);
            }));

        // Roadmap 1.5 (D14): the cookie that carries a sign-in to its second step also says whether its password was on the banned
        // list, which the account is told only once the code was right. It lasts Identity's five minutes from the password, however
        // often the page that asks for the code is loaded.
        services.Configure<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme,
            options =>
            {
                options.SlidingExpiration = false;
                options.Events.OnSigningIn = context => PasswordRecheck.Carry(context.HttpContext, context.Principal);
            });

        // Roadmap 1.5 (D3): __Host- cookies, Secure on every networked host (SessionCookies).
        services.AddHttpContextAccessor();
        foreach (var (scheme, name) in new[]
                 {
                     (IdentityConstants.ApplicationScheme, SessionCookies.Application),
                     (IdentityConstants.TwoFactorUserIdScheme, SessionCookies.TwoFactorUserId),
                     (IdentityConstants.TwoFactorRememberMeScheme, SessionCookies.TwoFactorRememberMe),
                     (IdentityConstants.ExternalScheme, SessionCookies.External),
                 })
        {
            services.AddOptions<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(scheme)
                .PostConfigure<Microsoft.AspNetCore.Http.IHttpContextAccessor, Microsoft.Extensions.Options.IOptionsMonitor<SignInSecurityOptions>>(
                    // The name before 1.5 is the one Identity gave the scheme ("Identity.TwoFactorUserId" and the like), or
                    // the cookie handler's default for one it left unnamed (the application cookie).
                    (options, accessor, security) => options.Cookie = SessionCookies.For(
                        options.Cookie, name,
                        string.IsNullOrEmpty(options.Cookie.Name)
                            ? Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.CookiePrefix + scheme
                            : options.Cookie.Name,
                        accessor, security));
        }
        services.AddOptions<Microsoft.AspNetCore.Antiforgery.AntiforgeryOptions>()
            .PostConfigure<Microsoft.AspNetCore.Http.IHttpContextAccessor, Microsoft.Extensions.Options.IOptionsMonitor<SignInSecurityOptions>>(
                // The name before 1.5 is antiforgery's own, made from the application's discriminator by its setup.
                (options, accessor, security) => options.Cookie = SessionCookies.For(
                    options.Cookie, SessionCookies.Antiforgery, options.Cookie.Name ?? ".AspNetCore.Antiforgery.AuthorityRecords", accessor, security));

        return services;
    }

    internal static void ConfigureProvider(
        DbContextOptionsBuilder options,
        DatabaseProvider provider,
        bool isAuth,
        IConfiguration configuration)
    {
        var connectionString = DatabaseProviderResolver.GetConnectionString(configuration, provider, isAuth);
        var migrationsAssembly = typeof(AppDbContext).Assembly.FullName;

        // Aggregates own several collections (an incident's NIBRS offenses, victims and offenders; a
        // case's assignments, status changes, tasks and filings), and EF always loads owned
        // collections. In one query those sibling collections multiply into a cartesian product, so
        // the records context loads each collection in its own query.
        var splitting = isAuth ? QuerySplittingBehavior.SingleQuery : QuerySplittingBehavior.SplitQuery;

        if (provider == DatabaseProvider.Postgres)
        {
            options.UseNpgsql(DatabaseProviderResolver.WithoutJit(connectionString), npgsql => npgsql.MigrationsAssembly(migrationsAssembly).UseQuerySplittingBehavior(splitting));
            options.ReplaceService<IMigrationsAssembly, PostgresMigrationsAssembly>();
        }
        else
        {
            // The tests' database. It has no migration set; the filter keeps the PostgreSQL migrations from being
            // reported as pending to a SQLite host (readiness).
            options.UseSqlite(connectionString, sqlite => sqlite.MigrationsAssembly(migrationsAssembly).UseQuerySplittingBehavior(splitting));
            options.ReplaceService<IMigrationsAssembly, SqliteMigrationsAssembly>();
        }
    }
}



