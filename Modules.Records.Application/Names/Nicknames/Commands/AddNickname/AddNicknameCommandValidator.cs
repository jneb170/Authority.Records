using FluentValidation;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Nicknames.Commands.AddNickname;

public sealed class AddNicknameCommandValidator : AbstractValidator<AddNicknameCommand>
{
    public AddNicknameCommandValidator()
    {
        RuleFor(x => x.GivenName)
            .NotEmpty().WithMessage("Given name is required.")
            .MaximumLength(NameNickname.MaxNameLength)
            .Must(HasLetters).WithMessage("Given name needs at least one letter.");
        RuleFor(x => x.Nickname)
            .NotEmpty().WithMessage("Nickname is required.")
            .MaximumLength(NameNickname.MaxNameLength)
            .Must(HasLetters).WithMessage("Nickname needs at least one letter.");
        RuleFor(x => x)
            .Must(x => MatchNormalizer.Name(x.GivenName) != MatchNormalizer.Name(x.Nickname))
            .When(x => HasLetters(x.GivenName) && HasLetters(x.Nickname))
            .OverridePropertyName(nameof(AddNicknameCommand.Nickname))
            .WithMessage("A nickname must differ from the given name.");
    }

    private static bool HasLetters(string? value) => MatchNormalizer.Name(value).Length > 0;
}
