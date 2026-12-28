namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Marks a MediatR request that touches only what the signed-in person keeps for themselves (their own theme and shortcuts), so it needs
/// a signed-in user and no permission (roadmap 3.11, D23 and "Permissions, visibility and audit"). A Super user, who holds no
/// permission of an agency, and somebody whose agencies are all inactive have it too. It stands in place of
/// <see cref="RequiresPermissionAttribute"/>, and <c>AuthorizationBehavior</c> refuses it when nobody is signed in. The request
/// must name no user, change nothing of an agency's, read nothing of one but what the person has without a choice of their own, and
/// touch no record; which requests carry it is a closed list in <c>CommandAuthorizationCoverageTests</c>.
/// </summary>
/// <param name="why">Why no permission is asked, for whoever reads the request.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class OwnAccountRequestAttribute(string why) : Attribute
{
    public string Why { get; } = why;
}
