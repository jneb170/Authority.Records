using FluentValidation;

namespace Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;

public sealed class ImportDpsOffenseCodesCommandValidator : AbstractValidator<ImportDpsOffenseCodesCommand>
{
    /// <summary>The Version 20 workbook is under 1 MB; anything far larger is not the DPS file.</summary>
    public const int MaxFileBytes = 10 * 1024 * 1024;

    public ImportDpsOffenseCodesCommandValidator()
    {
        RuleFor(x => x.Content)
            .NotEmpty().WithMessage("Choose the DPS offense code workbook to import.")
            .Must(c => c is null || c.Length <= MaxFileBytes)
            .WithMessage($"The file is larger than {MaxFileBytes / (1024 * 1024)} MB; the DPS offense code workbook is about 1 MB.");
    }
}
