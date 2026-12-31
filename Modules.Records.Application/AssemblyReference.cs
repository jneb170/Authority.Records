using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Behaviors;

namespace Modules.Records.Application
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddApplication(this IServiceCollection services)
        {
            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly);
                // Outermost: every request is audited, the ones the checks below refuse included (roadmap 1.4,
                // CJIS AU-2 c: unsuccessful attempts), and nothing a handler does can skip it. A page or endpoint whose
                // [Authorize] policy refuses before any request is sent is recorded from PR 4 of the 1.4 spec.
                cfg.AddOpenBehavior(typeof(AuditBehavior<,>));
                // A browser session locked for inactivity, or ended, is refused before anything else looks at the request
                // (roadmap 1.5 PR 3a, D1, D5); its refusal is recorded by the audit above.
                cfg.AddOpenBehavior(typeof(SessionGateBehavior<,>));
                // Role and demo-mode checks run next, so an unauthorized request does no
                // work at all (issue #125). Demo abuse limits run next, so an over-limit demo
                // request is rejected before any validation or handler work.
                cfg.AddOpenBehavior(typeof(AuthorizationBehavior<,>));
                // A privileged function asks for the password again unless it was given within the minutes the user's
                // agencies allow (roadmap 1.5 PR 7b, D19): after the permission, so who may not do it is refused, not asked, and before any work.
                cfg.AddOpenBehavior(typeof(ReauthenticationBehavior<,>));
                // A command on existing records is refused unless its permission's scope covers each (roadmap 1.3, PR 5).
                cfg.AddOpenBehavior(typeof(RecordScopeBehavior<,>));
                cfg.AddOpenBehavior(typeof(DemoRateLimitBehavior<,>));
                cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
                // Innermost: record queries report a timed-out lock as free (issue #127).
                cfg.AddOpenBehavior(typeof(LockExpiryBehavior<,>));
                // Every record in an answer carries its current content version (1.25 PR 5).
                cfg.AddOpenBehavior(typeof(RecordVersionBehavior<,>));
            });

            services.AddTransient<Common.Locks.RecordLockStateResolver>();
            // An incident's officers of record (post-MVP item 1), named in the saves that create and change the report.
            services.AddTransient<Officers.OfficersOfRecordWriter>();
            // Starts the draft report of a call dispatch says needs one (roadmap 1G.0, D17), for the worker that does.
            services.AddTransient<Interfaces.Suggestions.CallDraftMaker>();
            services.AddTransient<Interfaces.Suggestions.CallChangeApplier>();
            services.AddTransient<Evidence.Holds.EvidenceLinkHolds>();
            services.AddTransient<CourtOrderRegister.CourtOrderTextReading>();
            services.AddTransient<CourtOrderRegister.CourtOrderPrivateCopyReview>();
            services.AddTransient<CourtOrderRegister.CourtOrderRecordTrail>();
            services.AddTransient<FieldContacts.Commands.FieldContactServices>();
            services.AddTransient<FieldContacts.FieldContactPresenter>();
            // The role writes of user administration (roadmap 1.3 PR 7b): the one copy of D27 and D37 for agency administrators.
            services.AddTransient<Roles.UserRoleAssignment>();
            // An account made and given its roles by those rules, for the Users page and an agency's setup (roadmap 1.5 PR 9).
            services.AddTransient<Users.UserAccountOpening>();
            services.AddTransient<Configurations.Setup.FirstAdministratorAccount>();
            // And those of the roles given in one agency for dates (roadmap 1.3R PR 5b), by the same rules.
            services.AddTransient<Roles.RoleAssignmentRequests>();
            services.AddTransient<Roles.Queries.GetUserRoleAssignments.UserRoleReading>();
            services.AddTransient<Organization.Queries.PersonnelReading>();
            services.AddTransient<Narratives.Templates.IPeoplesOwnTemplates, Narratives.Templates.PeoplesOwnTemplates>();
            // The separation rules that keep permissions apart (roadmap 1.3 PR 7c, D27).
            services.AddTransient<Roles.ISeparationOfDuties, Roles.SeparationOfDuties>();
            // An agency keeps an administrator on every day ahead, and the saves that could take the last one take turns (1.3R, R14).
            services.AddTransient<Roles.LastAdministratorRule>();
            // Whom a Super user may unlock: an administrator nobody else can (roadmap 1.5).
            services.AddTransient<Users.LockedOutAdministratorRule>();
            services.AddTransient<Roles.PermissionHolders>();

            // Roadmap 1.5 PR 3a: hosts with browser sessions replace it (Shared.Infrastructure's SessionGate).
            services.TryAddScoped<ISessionGate, NoSessionGate>();
            // Roadmap 1.5 PR 7b: the rule for privileged functions, which the management services' proxies ask too.
            services.TryAddSingleton<Common.Privileged.ReauthenticationUses>();
            services.TryAddScoped<Common.Privileged.PrivilegedFunctionCheck>();

            // Roadmap 1.4 audit. Hosts replace the writer (Shared.Infrastructure), the origin (the UI host: address,
            // session, Web or Api) and the tokenizer (the audit key ring); these defaults keep tests and background
            // work audited as System, with identifiers recorded only as "provided".
            services.TryAddScoped<Abstractions.Audit.IAuditWriter, Common.Audit.ScopedAuditWriter>();
            // Roadmap 1.3, D22: opens of and refused attempts at restricted records get rows of their own.
            services.TryAddScoped<Common.Audit.IRestrictedRecordAccessLog, Common.Audit.RestrictedRecordAccessLog>();
            // A refused attempt's row is decided after the answer (#505). The host runs the drain (Shared.Infrastructure);
            // hosts without one, such as tests, call DrainAsync themselves.
            services.TryAddSingleton<Common.Audit.RestrictedRefusalProcessor>();
            // Roadmap 1.8, D16: a stored file that fails its check is refused with a critical log and an Integrity row.
            services.TryAddScoped<Attachments.AttachmentIntegrityAlarm>();
            services.TryAddScoped<Abstractions.Audit.IAuditOrigin>(_ => Abstractions.Audit.SystemAuditOrigin.Instance);
            services.TryAddSingleton<Abstractions.Audit.IAuditIdentifierTokenizer, Abstractions.Audit.NoAuditIdentifierTokenizer>();
            // The audit trail's integrity status, verification and alert acknowledgement (roadmap 1.4 PR 5e): the host's.
            services.TryAddScoped<Abstractions.Audit.IAuditIntegrity, Abstractions.Audit.NoAuditIntegrity>();
            // The check of an item's chain of custody against the trail, for its print (roadmap 1.11, D21): the host's.
            services.TryAddSingleton<Abstractions.Audit.IEvidenceChainVerification, Abstractions.Audit.NoEvidenceChainVerification>();
            services.TryAddSingleton<Admin.Commands.VerifyAuditIntegrity.AuditVerificationThrottle>();
            // Each user's identifier lookups in the audit log this hour (AuditIdentifierLookupsPerHour, roadmap 1.4 PR 6b2).
            services.TryAddSingleton<Admin.Queries.GetAuditLogs.AuditIdentifierLookupLimiter>();
            services.TryAddSingleton<Common.Audit.AuditReadCoalescer>(_ => new Common.Audit.AuditReadCoalescer());
            services.TryAddSingleton<Common.Audit.AuditDisplayNameCache>(_ => new Common.Audit.AuditDisplayNameCache());
            // Whether an agency records its successful reference reads (AuditRecordReferenceReads, roadmap 1.4 PR 5d).
            services.TryAddSingleton<Common.Audit.AuditReferenceReadCache>(_ => new Common.Audit.AuditReferenceReadCache());
            services.TryAddScoped<Common.Audit.IAuditReferenceReads, Common.Audit.AuditReferenceReads>();

            // NibrsArresteeDetailsValidator is built by the arrestee commands' validators with the rule each needs (its
            // constructor takes it), never resolved: registering it would fail the Development host's validation of the
            // container at start (scripts/run-local-demo.sh --test-clock, roadmap 1.5 PR 3a).
            // LookupFieldRules is the same: RunLookupValidator builds it for the kind that is asked (roadmap 1G.1).
            services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly,
                filter: v => v.ValidatorType != typeof(Nibrs.Arrestees.NibrsArresteeDetailsValidator) && v.ValidatorType != typeof(Lookups.LookupFieldRules));

            // Roadmap 1G.1 (D12, D33): the answers of the state system, in this host's memory alone, and the one connection that can be asked.
            services.TryAddSingleton<Lookups.LookupHold>();
            services.TryAddScoped<Lookups.LookupConnections>();

            // Defaults apply unless a host binds the "Demo:RateLimit" section.
            services.AddOptions<DemoRateLimitOptions>();
            services.AddOptions<DemoModeOptions>();

            // Hosts (Shared.Infrastructure / UI) replace this with a real
            // implementation; the null default keeps consumers safe for tests
            // and background services that don't have a current user.
            services.TryAddScoped<ICurrentUserContext, NullCurrentUserContext>();

            // Who holds a role where is the accounts' to answer (roadmap 1.3R, R12): Shared.Infrastructure replaces this, and
            // a host without accounts has nobody in any role.
            services.TryAddScoped<IUserAgencyRoles, NoUserAgencyRoles>();
            // What the last-administrator rule asks of the accounts (R14), which every save it covers goes through.
            services.TryAddScoped<IAccessChangeLock, NoAccessChangeLock>();
            services.TryAddScoped<IUserRoleStore, NoAccounts>();
            services.TryAddScoped<IAgencyDirectory, NoAccounts>();
            services.TryAddScoped<IUserAffiliations, NoAccounts>();
            services.TryAddScoped<IAccountLockouts, NoAccounts>();

            // Nobody calls in with a key but on the UI host's systems routes, which replace this (roadmap 1G.0 PR 3, D25).
            services.TryAddScoped<Interfaces.Systems.IInterfaceCaller>(_ => Interfaces.Systems.NoInterfaceCaller.Instance);

            // Shared.Infrastructure replaces this with the Identity-backed directory. The fallback
            // counts every user as a demo account, so the all-visitors cap stays as strict as before.
            services.TryAddScoped<IDemoAccountDirectory, AllUsersAreDemoAccounts>();

            // Short-lived contexts for scoped services' lookups. Shared.Infrastructure replaces
            // this with one that creates and disposes its own context.
            services.TryAddScoped<IApplicationDbContextFactory, ContainerApplicationDbContextFactory>();

            // Each agency's roles (roadmap 1.3): read once per agency and shared by every user until they change.
            services.TryAddSingleton<Roles.AgencyRoleCache>();
            // Each agency's use of its charges, worked out once a day for the order of its pickers (post-MVP item 11).
            services.TryAddSingleton<Charges.Queries.SearchCharges.ChargeUseCache>();
            services.TryAddScoped<IAgencyRolePermissions, Roles.AgencyRolePermissions>();

            // Each agency's modules (roadmap 1.3): a module switched off takes its permissions from everyone.
            services.TryAddSingleton<ModuleAccess.AgencyModuleCache>();
            services.TryAddScoped<IAgencyModules, ModuleAccess.AgencyModules>();

            // Each agency's structure (roadmap 1.3): units and dated assignments, read once and shared until they change.
            services.TryAddSingleton<Organization.AgencyOrganizationCache>();
            services.TryAddScoped<IUserOrganization, Organization.UserOrganizationResolver>();

            // What the current user may see of the agency's records; every list and related-record query applies it.
            services.TryAddScoped<IRecordAccessContext, CurrentRecordAccess>();

            // Who may decide a report's review beyond the permission (roadmap 1.1): agency-wide until 1.3's units.
            services.TryAddScoped<Incidents.Review.IReportReviewerScope, Incidents.Review.AgencyWideReportReviewerScope>();

            // Agency wall-clock "now" for the arrest and citation future-date rules (#134).
            services.TryAddScoped<Domain.Abstractions.IAgencyTimeZoneProvider, AgencyTimeZoneProvider>();
            services.TryAddScoped<Domain.Abstractions.ILocalTimeEntryPolicyProvider, LocalTimeEntryPolicyProvider>();
            services.TryAddScoped<IAgencyWallClock, AgencyWallClock>();

            // Release copies (roadmap 1.19): an incident's releasable elements and the protections read to decide.
            // Transient, like the AppDbContext it reads through, so two requests on one circuit never share a context.
            services.TryAddTransient<Release.Copies.IncidentReleaseBuilder>();

            return services;
        }
    }
}
