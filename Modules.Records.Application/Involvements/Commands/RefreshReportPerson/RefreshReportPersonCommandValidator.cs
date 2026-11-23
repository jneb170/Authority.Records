using FluentValidation;

namespace Modules.Records.Application.Involvements.Commands.RefreshReportPerson;

public sealed class RefreshReportPersonCommandValidator : AbstractValidator<RefreshReportPersonCommand>
{
    public RefreshReportPersonCommandValidator()
    {
        RuleFor(x => x.InvolvementId).NotEmpty();
    }
}
