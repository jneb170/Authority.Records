using Modules.Records.Application.Common;
using Modules.Records.Application.Organization.Queries;

namespace Modules.Records.Application.Cases.Queries.GetCaseAssignees;

internal static class CaseAssigneeNames
{
    /// <summary>
    /// A name of the case assignee picker and the caseload as the reader is told it. The directory lists an account with no
    /// name by its email or sign-in name, and an old one can have an email for a name: whoever manages users
    /// (<c>admin.users</c>, which shows emails) sees it as listed, anybody else "User without a name".
    /// </summary>
    public static string Shown(string listed, bool managesUsers) =>
        managesUsers ? listed : AccountNames.NameButNoEmail(listed) ?? OrganizationDtos.UserWithoutName;
}
