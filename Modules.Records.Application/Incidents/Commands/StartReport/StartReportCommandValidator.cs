using FluentValidation;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;

namespace Modules.Records.Application.Incidents.Commands.StartReport;

/// <summary>
/// The shape and size of the request that saves a whole new report (roadmap 4.13, entry by type, E20 step 1). The field rules of
/// each part are its own command's validators, which <see cref="StartReportHandler"/> runs before anything is used.
/// </summary>
public sealed class StartReportCommandValidator : AbstractValidator<StartReportCommand>
{
    public StartReportCommandValidator()
    {
        RuleFor(x => x.StartKey).NotEmpty().WithMessage("A start key is required: the entry page makes one when it opens.");
        RuleFor(x => x.Details).NotNull().WithMessage("Incident details are required.");

        RuleFor(x => x.Place)
            .Must(p => p is null || (p.LocationId is null) != (p.New is null))
            .WithMessage("Give the place as one in the location index or as a new one, not both.")
            .Must(p => p?.LocationId != Guid.Empty)
            .WithMessage("The place is not a location.");

        RuleFor(x => x.People)
            .Must(people => people is null || people.Count <= StartReportCommand.MaxPeople)
            .WithMessage($"A report is started with at most {StartReportCommand.MaxPeople} people and organizations. Add the others once it is saved.")
            .Must(people => people is null || people.All(p => p is not null))
            .WithMessage("Each entry of people is a person or an organization.")
            .Must(people => Refs(people).Distinct(StringComparer.Ordinal).Count() == Refs(people).Count())
            .WithMessage("Each ref is used once in a request.")
            .Must(people => Ids(people).Distinct().Count() == Ids(people).Count())
            .WithMessage("Each person in the name index is given once, with all their roles.");

        RuleForEach(x => x.People).ChildRules(person =>
        {
            person.RuleFor(p => p.NameId)
                .Must((p, id) => (id is null) != (p.New is null))
                .WithMessage("Give the person as one in the name index or as a new one, not both.")
                .NotEqual(Guid.Empty).WithMessage("The person is not a name record.");
            person.RuleFor(p => p.Ref)
                .NotEmpty().When(p => p.New is not null).WithMessage("A new person or organization needs a ref.")
                .MaximumLength(StartReportCommand.MaxRefLength);
            person.RuleFor(p => p.Roles)
                .NotEmpty().WithMessage("Give the person's role on the report.")
                .Must(roles => roles is null || roles.Count <= StartReportCommand.MaxRolesPerPerson)
                .WithMessage($"A person has at most {StartReportCommand.MaxRolesPerPerson} roles on a report.")
                .Must(roles => roles is null || roles.All(r => r is not null && r.RoleId != Guid.Empty))
                .WithMessage("Role is required.")
                .Must(roles => roles is null || roles.Where(r => r is not null).Select(r => r.RoleId).Distinct().Count() == roles.Count(r => r is not null))
                .WithMessage("Each role is given once for a person.");
            person.RuleFor(p => p.DifferentFromRefs)
                .Must(refs => refs is null || refs.Count <= StartReportCommand.MaxPeople)
                .WithMessage("Too many entries are confirmed as different people.");
        }).When(x => x.People is not null && x.People.All(p => p is not null));

        RuleFor(x => x.Officers)
            .Must(officers => officers is null || officers.All(o => o is not null))
            .WithMessage("Each entry of officers is an officer.");

        RuleFor(x => x.ChargeIds)
            .Must(ids => ids is null || ids.Count <= StartReportCommand.MaxCharges)
            .WithMessage($"A report is started with at most {StartReportCommand.MaxCharges} charges. Add the others once it is saved.")
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Each charge is one of the agency's charges.")
            .Must(ids => ids is null || ids.Distinct().Count() == ids.Count)
            .WithMessage("Each charge is given once.");

        RuleFor(x => x.NotTheSameReportAs)
            .Must(ids => ids is null || ids.Count <= FindPossibleDuplicateIncidentsQuery.MaxResults)
            .WithMessage($"Confirm at most {FindPossibleDuplicateIncidentsQuery.MaxResults} reports, the ones shown.");
    }

    private static IEnumerable<string> Refs(IReadOnlyList<StartReportPerson>? people) =>
        (people ?? []).Where(p => !string.IsNullOrEmpty(p?.Ref)).Select(p => p.Ref!);

    private static IEnumerable<Guid> Ids(IReadOnlyList<StartReportPerson>? people) =>
        (people ?? []).Where(p => p?.NameId is not null).Select(p => p.NameId!.Value);
}
