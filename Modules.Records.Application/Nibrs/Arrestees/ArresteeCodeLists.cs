using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Nibrs.Arrestees;

/// <summary>
/// What a citation's NIBRS section needs to show and edit its arrestee fields (DE 43 to 52, roadmap 1.2) without holding
/// a NIBRS rule of its own (classic retirement B6, the React citation): the FBI's values of each element with their
/// meanings and the arrest offenses offered for DE 45, read from the tables the save's validator
/// (<see cref="NibrsArresteeDetailsValidator"/>) and the check apply. The incident's lists
/// (<see cref="GetNibrsCodeListsQuery"/>) ask for <see cref="Permissions.IncidentRead"/>, which a citation's reader may
/// not hold; these ask for the citation's own read permission.
/// </summary>
/// <remarks>The FBI's code tables are national reference data, not criminal justice information: audited as a reference read.</remarks>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.Reference)]
public sealed record GetCitationNibrsCodeListsQuery : IRequest<NibrsArresteeCodeListsDto>;

/// <summary>
/// The same lists for an arrest's NIBRS section (classic retirement B11, the React arrest), under the arrest's own read
/// permission, which an arrest's reader holds without <see cref="Permissions.IncidentRead"/> or
/// <see cref="Permissions.CitationRead"/>.
/// </summary>
/// <remarks>National reference data, audited as a reference read, as the citation's.</remarks>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.Reference)]
public sealed record GetArrestNibrsCodeListsQuery : IRequest<NibrsArresteeCodeListsDto>;

/// <summary>The NIBRS code lists of an arrestee's fields.</summary>
/// <param name="TypeOfArrest">DE 43, with X = another agency reports the arrest. A citation's is always S, set by the server.</param>
/// <param name="MultipleArresteeSegments">DE 44, which the links set: shown, never entered.</param>
/// <param name="ArrestOffenses">
/// DE 45: every current offense an arrest can be reported under, Group A and Group B, in the FBI's order; none federal-only,
/// and not 09C Justifiable Homicide, which is no arrest offense (error 670).
/// </param>
/// <param name="ArmedWith">DE 46: at most <see cref="NibrsCodeListDto.MaxValues"/> values; 01 = Unarmed stands alone.</param>
/// <param name="AutomaticWeapons">The DE 46 values that may be marked automatic: the firearms.</param>
/// <param name="AgeCodes">
/// DE 47's coded values an arrestee may take. Beside them an age is a number of years from 01 to 98 or a range of two
/// ages, the younger first ("2530"); the save reads the text and refuses anything else with the reason.
/// </param>
/// <param name="Sex">DE 48.</param>
/// <param name="Race">DE 49.</param>
/// <param name="Ethnicity">DE 50.</param>
/// <param name="ResidentStatus">DE 51.</param>
/// <param name="JuvenileDisposition">DE 52, only for an arrestee under 18.</param>
public sealed record NibrsArresteeCodeListsDto(
    NibrsCodeListDto TypeOfArrest,
    NibrsCodeListDto MultipleArresteeSegments,
    IReadOnlyList<NibrsArrestOffenseDto> ArrestOffenses,
    NibrsCodeListDto ArmedWith,
    IReadOnlyList<string> AutomaticWeapons,
    NibrsCodeListDto AgeCodes,
    NibrsCodeListDto Sex,
    NibrsCodeListDto Race,
    NibrsCodeListDto Ethnicity,
    NibrsCodeListDto ResidentStatus,
    NibrsCodeListDto JuvenileDisposition);

/// <summary>One offense DE 45 may take.</summary>
/// <param name="Code">The offense code, such as "13B" or "90D".</param>
/// <param name="Name">The FBI's name of the offense.</param>
/// <param name="Group">"Group A" or "Group B".</param>
public sealed record NibrsArrestOffenseDto(string Code, string Name, string Group);

public sealed class GetCitationNibrsCodeListsHandler : IRequestHandler<GetCitationNibrsCodeListsQuery, NibrsArresteeCodeListsDto>
{
    public Task<NibrsArresteeCodeListsDto> Handle(GetCitationNibrsCodeListsQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(NibrsArresteeCodeLists.All);
}

public sealed class GetArrestNibrsCodeListsHandler : IRequestHandler<GetArrestNibrsCodeListsQuery, NibrsArresteeCodeListsDto>
{
    public Task<NibrsArresteeCodeListsDto> Handle(GetArrestNibrsCodeListsQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(NibrsArresteeCodeLists.All);
}

/// <summary>The arrestee lists, the same for every agency and caller.</summary>
public static class NibrsArresteeCodeLists
{
    /// <summary>09C Justifiable Homicide: no arrest offense (error 670).</summary>
    private const string JustifiableHomicide = "09C";

    /// <summary>DE 47's codes without the infant ones, which only a victim takes (the validator's <c>allowInfantCodes: false</c>).</summary>
    private static readonly NibrsCodeList ArresteeAges = new("DE 47", "Age of Arrestee",
        NibrsAge.Codes.Codes.Where(c => !NibrsAge.VictimOnlyCodes.Contains(c.Code)).ToList());

    /// <summary>How many weapons DE 46 takes (the validator's limit).</summary>
    public const int MaxArmedWith = 2;

    public static readonly NibrsArresteeCodeListsDto All = new(
        NibrsCodeListDto.From(NibrsArrestTypes.All),
        NibrsCodeListDto.From(NibrsCodes.MultipleArresteeSegments),
        NibrsOffenses.All
            .Where(o => !o.FederalOnly && o.Code != JustifiableHomicide)
            .Select(o => new NibrsArrestOffenseDto(o.Code, o.Name, o.GroupName))
            .ToList(),
        NibrsCodeListDto.From(NibrsCodes.ArresteeArmedWith, MaxArmedWith),
        NibrsCodes.ArresteeArmedWith.Codes.Select(c => c.Code).Where(NibrsCodes.FirearmWeapons.Contains).ToList(),
        NibrsCodeListDto.From(ArresteeAges),
        NibrsCodeListDto.From(NibrsCodes.Sex),
        NibrsCodeListDto.From(NibrsCodes.Race),
        NibrsCodeListDto.From(NibrsCodes.Ethnicity),
        NibrsCodeListDto.From(NibrsCodes.ArresteeResidentStatus),
        NibrsCodeListDto.From(NibrsCodes.JuvenileDisposition));
}
