namespace Modules.Records.Application.Common;

/// <summary>What of an account's first and last name is a person's name.</summary>
public static class AccountNames
{
    /// <summary>
    /// <paramref name="name"/>, or null when it holds an email address and so is no name. An account from before both names were
    /// required can have an email for a name, and not always the one it signs in with now; no person's name has an @.
    /// Lists and pickers treat such an account as one with no name, so that an email is not told to a reader who is not shown
    /// emails. A name already kept on a record is not changed.
    /// </summary>
    public static string? NameButNoEmail(string? name) => name is null || name.Contains('@') ? null : name;
}
