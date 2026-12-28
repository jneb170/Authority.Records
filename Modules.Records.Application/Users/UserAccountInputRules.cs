using System.Linq.Expressions;
using FluentValidation;

namespace Modules.Records.Application.Users;

/// <summary>
/// The fields the Users page's form requires (classic B1a), checked on the server for a client that is not behind the form:
/// a first name, a last name and an e-mail address (the page's e-mail input checks its form), a home agency, and at least
/// one role. Shared by the create and update requests. Who may give which role or agency is the user service's
/// (<see cref="Abstractions.IUserAccountAdministration"/>), not a rule here.
/// </summary>
public static class UserAccountInputRules
{
    /// <summary>Wide enough for any person's name; the accounts table stores the names as unbounded text.</summary>
    public const int MaxNameLength = 100;

    /// <summary>The accounts table's width for the e-mail address and the user name it also is (Identity's 256).</summary>
    public const int MaxEmailLength = 256;

    public static void AddAccountRules<T>(
        this AbstractValidator<T> validator,
        Expression<Func<T, string>> firstName,
        Expression<Func<T, string>> lastName,
        Expression<Func<T, string>> email,
        Expression<Func<T, Guid>> primaryAgencyId,
        Expression<Func<T, IReadOnlyList<string>>> roles,
        Expression<Func<T, IReadOnlyList<Guid>>> agencyIds)
    {
        validator.AddPersonRules(firstName, lastName, email);
        validator.RuleFor(primaryAgencyId)
            .NotEqual(Guid.Empty).WithMessage("Choose the primary agency.");
        validator.RuleFor(roles)
            .Must(r => r is not null && r.Any(role => !string.IsNullOrWhiteSpace(role))).WithMessage("At least one role is required.");
        validator.RuleFor(agencyIds)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty)).WithMessage("An agency id is empty.");
    }

    /// <summary>
    /// The fields that say whose account it is, the first administrator's in an agency's setup too (roadmap 1.5 PR 9), whose
    /// home agency is the one being set up.
    /// </summary>
    public static void AddPersonRules<T>(
        this AbstractValidator<T> validator,
        Expression<Func<T, string>> firstName,
        Expression<Func<T, string>> lastName,
        Expression<Func<T, string>> email)
    {
        validator.RuleFor(firstName)
            .Must(s => !string.IsNullOrWhiteSpace(s)).WithMessage("Enter the first name.")
            .Must(s => s is null || s.Trim().Length <= MaxNameLength).WithMessage($"The first name can be at most {MaxNameLength} characters.");
        validator.RuleFor(lastName)
            .Must(s => !string.IsNullOrWhiteSpace(s)).WithMessage("Enter the last name.")
            .Must(s => s is null || s.Trim().Length <= MaxNameLength).WithMessage($"The last name can be at most {MaxNameLength} characters.");
        validator.RuleFor(email)
            .Cascade(CascadeMode.Stop)
            .Must(s => !string.IsNullOrWhiteSpace(s)).WithMessage("Enter the e-mail address.")
            .Must(s => s.Trim().Length <= MaxEmailLength).WithMessage($"The e-mail address can be at most {MaxEmailLength} characters.")
            .Must(s => LooksLikeEmail(s.Trim())).WithMessage("Enter a valid e-mail address.");
    }

    /// <summary>One <c>@</c>, neither first nor last (FluentValidation's ASP.NET Core-compatible check), and no white space.</summary>
    private static bool LooksLikeEmail(string email)
    {
        var at = email.IndexOf('@');
        return at > 0 && at < email.Length - 1 && at == email.LastIndexOf('@') && !email.Any(char.IsWhiteSpace);
    }

    /// <summary>The roles as the page sends them: each once, blanks dropped.</summary>
    public static IReadOnlyList<string> Roles(IReadOnlyList<string>? roles) =>
        (roles ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The agencies as the page sends them: each once.</summary>
    public static IReadOnlyList<Guid> Agencies(IReadOnlyList<Guid>? agencyIds) => (agencyIds ?? []).Distinct().ToList();
}
