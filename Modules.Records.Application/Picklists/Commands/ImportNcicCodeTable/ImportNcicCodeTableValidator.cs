using FluentValidation;
using Modules.Records.Application.Picklists.Ncic;

namespace Modules.Records.Application.Picklists.Commands.ImportNcicCodeTable;

public sealed class ImportNcicCodeTableValidator : AbstractValidator<ImportNcicCodeTableCommand>
{
    public ImportNcicCodeTableValidator()
    {
        RuleFor(x => x.PicklistType)
            .Must(type => NcicCodeTables.For(type) is not null)
            .WithMessage(x => $"There is no NCIC code table for the {x.PicklistType} picklist.");
    }
}
