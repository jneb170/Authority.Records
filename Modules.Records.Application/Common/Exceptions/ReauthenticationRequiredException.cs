namespace Modules.Records.Application.Common.Exceptions;

/// <summary>
/// Thrown when a privileged function is asked for by somebody whose latest sign-in or password check is older than
/// <c>PrivilegedReauthenticationMinutes</c> (roadmap 1.5 PR 7b, D19; CJIS IA-11): by <c>ReauthenticationBehavior</c> for a MediatR
/// request, by the management services' proxies for a call, and by <c>PrivilegedFunctionCheck</c> for the page where somebody
/// replaces their own authenticator. Nothing was done. The HTTP API answers it 401
/// <c>reauthentication-required</c>, and the React screens ask for the password and send the request again; a page Blazor serves
/// shows it with a link to <c>/account/unlock</c>. Not an <see cref="UnauthorizedAccessException"/>, which pages and endpoints
/// catch as a permission refusal: the person may do this, once they have said again who they are.
/// </summary>
public sealed class ReauthenticationRequiredException : Exception
{
    public const string DefaultMessage = "Enter your password again to make this change. Nothing has been changed yet.";

    public ReauthenticationRequiredException() : base(DefaultMessage) { }
}
