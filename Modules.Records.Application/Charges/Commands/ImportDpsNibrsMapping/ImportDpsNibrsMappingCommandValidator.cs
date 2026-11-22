using FluentValidation;

namespace Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;

public sealed class ImportDpsNibrsMappingCommandValidator : AbstractValidator<ImportDpsNibrsMappingCommand>
{
    /// <summary>The table published for Version 20 is about 200 KB.</summary>
    public const int MaxFileBytes = 10 * 1024 * 1024;

    public ImportDpsNibrsMappingCommandValidator()
    {
        RuleFor(x => x.Content)
            .NotEmpty().WithMessage("Choose the Texas UCR Offense Code Table workbook to import.")
            .Must(c => c is null || c.Length <= MaxFileBytes)
            .WithMessage($"The file is larger than {MaxFileBytes / (1024 * 1024)} MB; the Texas UCR Offense Code Table is about 200 KB.");
    }
}
