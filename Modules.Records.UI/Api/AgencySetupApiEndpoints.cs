using MediatR;
using Modules.Records.Application.Configurations.Setup;

namespace Modules.Records.UI.Api;

/// <summary>
/// Setting up a new agency from the defaults (roadmap 1.26), the same requests as the Agencies page. Held by a
/// jurisdiction admin (<c>jurisdiction.agency-setup</c>): the Admin of no agency, made on the Super pages. An agency's own
/// Admin does not hold it. The jurisdiction is the caller's; an agency of another is not found. The page's form makes no first
/// administrator (roadmap 1.5 PR 9): only the wizard and this route's <c>administrator</c> do.
/// </summary>
public static class AgencySetupApiEndpoints
{
    public static RouteGroupBuilder MapAgencySetupApi(this RouteGroupBuilder api)
    {
        var agencies = api.MapGroup("/agencies").WithTags("Agencies");

        agencies.MapGet("/setup-defaults", (ISender sender, CancellationToken ct) => sender.Send(new GetAgencySetupDefaultsQuery(), ct))
            .WithSummary("What setting up an agency asks for, with each value's default, and what setup applies and leaves to the agency")
            .WithDescription("fields lists the values POST /agencies takes besides name and code: the state (the jurisdiction's by default), the time "
                + "zone, the clock and the three number formats, each with its default and allowed values from the settings catalog. fromRegion lists "
                + "what the new agency has from its region without storing anything, and what the region locked. applies says "
                + "what setup writes; stillToAdd what has no sensible default (the first administrator, courts, official code tables, Texas DPS charges). "
                + "administratorStillToAdd is the line of stillToAdd about the first administrator, which POST /agencies can make "
                + "instead, and administratorRoles the roles they can be given. roles lists the default roles, each with why a new agency cannot start "
                + "with it retired (notRetired, null when it can), defaultUnits the units it can start from, and unitsStillToAdd the line of "
                + "stillToAdd about units.");

        agencies.MapPost("/", SetUpAsync)
            .Produces<AgencySetUpResult>(StatusCodes.Status201Created)
            .WithSummary("Set up a new agency in the caller's jurisdiction from the defaults")
            .WithDescription("Checks every value against the settings catalog's rules for the chosen state (a refusal is a 400 under the setting's "
                + "key, or state; a code another agency of the jurisdiction uses is a 400 under code), stores the state, the time zone and any "
                + "chosen value the agency would not have from its region or by default, gives every picklist that is not an official code table its default items, and creates "
                + "the agency, active, with the caller as a member. No charges are loaded. Audited, under the new agency. "
                + "roles, which may be left out, changes the default roles: each entry names one by its key, with the agency's name for it, or retire to "
                + "start without it. A role left out keeps the code's name, and every role the code's permissions: setup makes no role and changes no permission. "
                + "Admin is never retired, nor a role a setting names, nor one the caller holds that grants more than Admin does. units, which may be left out, creates up to 50 units at the top of the agency's structure, "
                + "each with a name and a code of its own; nobody is put in them. A refusal is a 400 under the entry's place (Roles[2].Name, Units[0].Code). "
                + "administrator, which may be left out, makes the agency's first administrator as POST /users would: a home "
                + "agency of the new one, the Admin role and any other given (none that roles retires, and never one whose permissions the caller does not hold: 403), and a temporary password "
                + "the application generates, in this answer only (administrator.temporaryPassword), which they must replace at their first "
                + "sign-in, within 7 days. What refuses them is a 400 under administrator.email or another field of theirs, or a 403, and then no agency "
                + "is made either. If the account fails after that, the agency stands, administrator is null and "
                + "administratorNotCreated says so and what to do: add them with POST /users or, where an account was left with no role, give it one or delete it first.");

        agencies.MapPost("/{id:guid}/apply-defaults", ApplyDefaultsAsync)
            .Produces<AgencyDefaultsResult>()
            .WithSummary("Apply the defaults an existing agency of the jurisdiction is missing")
            .WithDescription("For an agency created before setup existed. Writes only what is missing, and only what the agency already runs "
                + "on: a missing state or time zone at its default (what an unset one means), and the default items of each picklist with none. "
                + "No body. A setting reset to its default counts as present and a picklist with any item is left as it is, so it never changes "
                + "how the agency behaves and running it again changes nothing. The response lists what was written, empty when nothing was. "
                + "A 404 for an agency of another jurisdiction.");

        return agencies;
    }

    private static async Task<IResult> SetUpAsync(SetUpAgencyCommand request, ISender sender, CancellationToken ct)
    {
        var result = await sender.Send(request, ct);
        return TypedResults.Created((string?)null, result);
    }

    private static async Task<IResult> ApplyDefaultsAsync(Guid id, ISender sender, CancellationToken ct)
    {
        var result = await sender.Send(new ApplyAgencyDefaultsCommand(id), ct);
        return result is null ? ApiProblems.NotFound("agency", "jurisdiction") : TypedResults.Ok(result);
    }
}
