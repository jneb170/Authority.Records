using FluentValidation;
using Modules.Records.Application.Citations.Commands.IssueCitation;

namespace Modules.Records.Application.Citations.Validators;

/// <summary>
/// The request itself. Whether the citation holds everything it must carry is checked by the
/// aggregate against the stored record (<c>Citation.Issue</c>), since that needs the saved rows.
/// </summary>
public sealed class IssueCitationCommandValidator : AbstractValidator<IssueCitationCommand>
{
    public IssueCitationCommandValidator()
    {
        RuleFor(x => x.CitationId)
            .NotEmpty().WithMessage("Citation is required.");
    }
}
