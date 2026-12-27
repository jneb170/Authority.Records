using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.RecordNumbering;

namespace Modules.Records.UI.Api;

/// <summary>The agency numbers of incidents, arrests and citations (roadmap 3.10): so far the ones that more than one record has.</summary>
public static class RecordNumberApiEndpoints
{
    public static RouteGroupBuilder MapRecordNumberApi(this RouteGroupBuilder api)
    {
        var numbers = api.MapGroup("/record-numbers").WithTags("Record numbers");

        numbers.MapGet("/duplicates", async (int? pageNumber, int? pageSize, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetDuplicateNumbersQuery(pageNumber ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct)).Page)
            .Produces<PagedResult<DuplicateNumberDto>>()
            .WithSummary("The numbers that two or more incidents, arrests or citations of the agency share, each with those records, a page at a time")
            .WithDescription("Needs incident.correct-number. Records of different types may have the same number; only two of one type are listed. They are from before the server "
                + "refused a second use of a number, and nothing changes them but a person: an incident's by POST /incidents/{id}/correct-number, an arrest's or a citation's by saving it with "
                + "another. A number is listed when you may open at least two records that have it, within your permission's scope, with those alone, so none says that "
                + $"there is one you may not; recordCount is how many those are, and records the first {GetDuplicateNumbersHandler.MostRecords} of them. Letter case and "
                + $"blanks around a number make no difference. The page counts numbers; pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");

        return api;
    }
}
