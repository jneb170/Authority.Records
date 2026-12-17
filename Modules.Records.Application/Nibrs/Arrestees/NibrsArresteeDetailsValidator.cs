using FluentValidation;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Nibrs.Arrestees;

/// <summary>
/// Code membership and list sizes for the NIBRS arrestee fields, so a bad request gets field errors
/// before the domain, which checks again (<see cref="NibrsArresteeDetails.Normalized"/>). Blanks are
/// allowed: what is required is the check's to report.
/// </summary>
public sealed class NibrsArresteeDetailsValidator : AbstractValidator<NibrsArresteeDetails>
{
    public NibrsArresteeDetailsValidator(bool allowTypeOfArrest)
    {
        if (allowTypeOfArrest)
        {
            RuleFor(x => x.TypeOfArrest).Must(c => Blank(c) || NibrsArrestTypes.All.Contains(Code(c)))
                .WithMessage("Type of arrest (DE 43) is O, S, T, or X when another agency reports the arrest.");
        }
        else
        {
            RuleFor(x => x.TypeOfArrest).Must(Blank)
                .WithMessage("A citation is always reported as S = Summoned/Cited (DE 43); leave the type of arrest blank.");
        }

        RuleFor(x => x.ArrestOffenseCode).Must(c => Blank(c) || NibrsOffenses.IsKnown(Code(c)))
            .WithMessage("Choose a current NIBRS offense code for the arrest offense (DE 45).");
        RuleFor(x => x.ArmedWith).Cascade(CascadeMode.Stop).NotNull().Must(w => w.Count <= NibrsArresteeCodeLists.MaxArmedWith)
            .WithMessage("Enter at most two weapons the arrestee was armed with (DE 46).");
        RuleForEach(x => x.ArmedWith).Must(w => w is not null && NibrsCodes.ArresteeArmedWith.Contains(Code(w.Code)))
            .WithMessage("Choose what the arrestee was armed with from the DE 46 list.");
        RuleFor(x => x.Age).Must(a => Blank(a) || NibrsAge.TryParse(a!.Trim(), allowInfantCodes: false, out _, out _))
            .WithMessage("The age (DE 47) is 01 to 98, 99 for over 98, 00 when unknown, or a range such as 2530.");
        RuleFor(x => x.Sex).Must(c => Blank(c) || NibrsCodes.Sex.Contains(Code(c))).WithMessage("Sex (DE 48) is M, F or U.");
        RuleFor(x => x.Race).Must(c => Blank(c) || NibrsCodes.Race.Contains(Code(c))).WithMessage("Choose the race (DE 49) from its list.");
        RuleFor(x => x.Ethnicity).Must(c => Blank(c) || NibrsCodes.Ethnicity.Contains(Code(c))).WithMessage("Ethnicity (DE 50) is H, N or U.");
        RuleFor(x => x.ResidentStatus).Must(c => Blank(c) || NibrsCodes.ArresteeResidentStatus.Contains(Code(c)))
            .WithMessage("Resident status (DE 51) is R, N or U.");
        RuleFor(x => x.JuvenileDisposition).Must(c => Blank(c) || NibrsCodes.JuvenileDisposition.Contains(Code(c)))
            .WithMessage("The disposition of an arrestee under 18 (DE 52) is H or R.");
    }

    private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);

    private static string Code(string? value) => value?.Trim().ToUpperInvariant() ?? string.Empty;
}
