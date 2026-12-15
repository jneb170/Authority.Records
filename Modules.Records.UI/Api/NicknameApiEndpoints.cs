using MediatR;
using Modules.Records.Application.Names.Nicknames.Commands.AddNickname;
using Modules.Records.Application.Names.Nicknames.Commands.SetNicknameActive;
using Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;

namespace Modules.Records.UI.Api;

/// <summary>
/// The jurisdiction's nickname table, which name matching reads (roadmap 1.25 PR 14, slice G): a page of the pairs, adding
/// a local pair and switching a pair off or on, as the Nicknames page does, under <c>admin.name-index</c> and audited.
/// The table is the jurisdiction's, like the name index it serves. Loading the standard list is not offered here: that
/// request is the person search's too, and needs only <c>name.read</c> (owner, 15 December 2026).
/// </summary>
public static class NicknameApiEndpoints
{
    public static RouteGroupBuilder MapNicknameApi(this RouteGroupBuilder api)
    {
        var nicknames = api.MapGroup("/admin/nicknames").WithTags("Nicknames");

        nicknames.MapGet("/", ListAsync)
            .Produces<NicknamePageDto>()
            .WithSummary("A page of the jurisdiction's nickname pairs, by given name")
            .WithDescription("search matches either name, ignoring case and punctuation (at most 50 characters). Inactive pairs are "
                + "included unless includeInactive=false. page is 1-based; pageSize defaults to 50, at most 200. totalCount counts the "
                + "pairs that match, tableCount and activeCount the whole table. Needs admin.name-index.");

        nicknames.MapPost("/", async (AddNicknameCommand body, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, new CreatedIdResponse(await sender.Send(body, ct))))
            .Produces<CreatedIdResponse>(StatusCodes.Status201Created)
            .WithSummary("Add a local given name and nickname pair, for names the standard list lacks")
            .WithDescription("A pair the table already holds is refused. The next duplicate scan reads the table again. "
                + "Needs admin.name-index; audited.");

        nicknames.MapPost("/{id:guid}/activate", (Guid id, ISender sender, CancellationToken ct) => SetActiveAsync(id, true, sender, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Switch a nickname pair back on, so it counts as a match again")
            .WithDescription("Needs admin.name-index; audited.");

        nicknames.MapPost("/{id:guid}/deactivate", (Guid id, ISender sender, CancellationToken ct) => SetActiveAsync(id, false, sender, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Switch a nickname pair off: it stops counting as a match")
            .WithDescription("Pairs are never deleted, so a pair from the standard list stays off when the list is loaded again. "
                + "Needs admin.name-index; audited.");

        return nicknames;
    }

    /// <param name="search">Matches either name, ignoring case and punctuation.</param>
    /// <param name="includeInactive">Include the pairs switched off (default true).</param>
    /// <param name="page">1-based.</param>
    /// <param name="pageSize">Default 50, at most 200.</param>
    private static Task<NicknamePageDto> ListAsync(
        string? search, bool? includeInactive, int? page, int? pageSize, ISender sender, CancellationToken ct)
    {
        var size = pageSize ?? GetNicknamesQuery.DefaultPageSize;
        // A page number past what an int skip holds is left to the validator as a negative skip, never an overflow.
        var skip = (long)(Math.Max(page ?? 1, 1) - 1) * Math.Max(size, 0);
        return sender.Send(new GetNicknamesQuery(search, includeInactive ?? true, skip > int.MaxValue ? -1 : (int)skip, size), ct);
    }

    private static async Task<IResult> SetActiveAsync(Guid id, bool active, ISender sender, CancellationToken ct)
    {
        await sender.Send(new SetNicknameActiveCommand(id, active), ct);
        return TypedResults.NoContent();
    }
}
