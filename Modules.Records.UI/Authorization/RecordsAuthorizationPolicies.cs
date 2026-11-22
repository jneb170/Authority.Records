using Modules.Records.Application.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Modules.Records.UI.Authorization;

public static class RecordsAuthorizationPolicies
{
    public const string RecordsRead = "RecordsRead";
    public const string RecordsWrite = "RecordsWrite";
    public const string RecordsAdmin = "RecordsAdmin";
    public const string SuperOnly = "SuperOnly";
    public const string AdminOnly = "AdminOnly";

    // Same role groups as the commands' and queries' [RequiresRole], so a page guarded by a policy
    // admits exactly the users the server will serve. Dispatcher reads but does not write.
    private static readonly string[] WriteRoles = SplitRoles(RoleGroups.RecordWriters);
    private static readonly string[] ReadRoles  = SplitRoles(RoleGroups.AgencyStaff);

    private static string[] SplitRoles(string roleGroup) =>
        roleGroup.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static void RegisterPolicies(IServiceCollection services)
    {
        services.AddAuthorizationCore(options =>
        {
            options.AddPolicy(RecordsRead, policy =>
                policy.RequireRole(ReadRoles));

            options.AddPolicy(RecordsWrite, policy =>
                policy.RequireRole(WriteRoles));

            options.AddPolicy(RecordsAdmin, policy =>
                policy.RequireRole(RoleNames.Admin, RoleNames.Supervisor));

            options.AddPolicy(SuperOnly, policy =>
                policy.RequireRole(RoleNames.Super));

            options.AddPolicy(AdminOnly, policy =>
                policy.RequireRole(RoleNames.Admin));
        });
    }
}
