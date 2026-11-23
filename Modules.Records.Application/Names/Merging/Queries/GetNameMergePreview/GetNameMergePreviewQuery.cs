using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;

/// <summary>
/// Two names, by record number, compared for a merge: who they are, what is linked to each in the
/// reviewer's agency, the fields where they differ, the match evidence, and anything that stops
/// the merge. Null when either number is not a name in the jurisdiction.
/// </summary>
[RequiresRole(RoleGroups.NameIndexReviewers)]
public sealed record GetNameMergePreviewQuery(long FirstRecordNumber, long SecondRecordNumber) : IRequest<NameMergePreviewDto?>;
