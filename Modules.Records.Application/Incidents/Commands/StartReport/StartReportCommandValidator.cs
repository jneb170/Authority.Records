using FluentValidation;
using FluentValidation.Results;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Domain.Entities;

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
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Each charge is one of the agency's charges.")
            .Must(ids => ids is null || ids.Distinct().Count() == ids.Count)
            .WithMessage("Each charge is given once.");

        Things();
        StateAnswers();
    }

    /// <summary>
    /// The length of every list that is looked up in another or answered whole, before any other rule. The rules below look one
    /// list's entries up in another, which is quick for lists this long and would hold the server for a minute over two long ones:
    /// a list that is too long is refused alone. An entry's own short lists (its roles) are limited with its other rules.
    /// </summary>
    protected override bool PreValidate(ValidationContext<StartReportCommand> context, ValidationResult result)
    {
        var x = context.InstanceToValidate;
        AtMost(nameof(x.People), x.People, StartReportCommand.MaxPeople, "people and organizations");
        AtMost(nameof(x.ChargeIds), x.ChargeIds, StartReportCommand.MaxCharges, "charges");
        AtMost(nameof(x.Vehicles), x.Vehicles, StartReportCommand.MaxVehicles, "vehicles");
        AtMost(nameof(x.Property), x.Property, StartReportCommand.MaxItems, "property items");
        AtMost(nameof(x.Offenders), x.Offenders, StartReportCommand.MaxVictimsOrOffenders, "offenders");
        AtMost(nameof(x.Victims), x.Victims, StartReportCommand.MaxVictimsOrOffenders, "victims");
        Limit(nameof(x.Offenses), x.Offenses, IncidentOffense.MaxPerIncident, $"A report has at most {IncidentOffense.MaxPerIncident} offenses.");
        Limit(nameof(x.FamilyViolence), x.FamilyViolence?.Victims, StartReportCommand.MaxPeople,
            $"The family violence section names at most {StartReportCommand.MaxPeople} victims.");
        Limit(nameof(x.FilledAnswers), x.FilledAnswers, StartReportCommand.MaxFilledAnswers,
            $"At most {StartReportCommand.MaxFilledAnswers} answers are listed as filled in.");
        Limit(nameof(x.NotTheSameReportAs), x.NotTheSameReportAs, FindPossibleDuplicateIncidentsQuery.MaxResults,
            $"Confirm at most {FindPossibleDuplicateIncidentsQuery.MaxResults} reports, the ones shown.");
        return result.IsValid;

        void AtMost<T>(string property, IReadOnlyCollection<T>? list, int most, string what) =>
            Limit(property, list, most, $"A report is started with at most {most} {what}. Add the others once it is saved.");

        void Limit<T>(string property, IReadOnlyCollection<T>? list, int most, string message)
        {
            if (list?.Count > most)
                result.Errors.Add(new ValidationFailure(property, message));
        }
    }

    /// <summary>Property and vehicles (4.13 PR 9b).</summary>
    private void Things()
    {
        RuleFor(x => x.Vehicles)
            .Must(list => list is null || list.All(v => v is not null))
            .WithMessage("Each entry of vehicles is a vehicle.")
            .Must(list => Once(list, v => v.Ref))
            .WithMessage("Each ref is used once in a request.")
            .Must(list => Once(list, v => v.VehicleId))
            .WithMessage("Each vehicle in the vehicle index is given once, with all its roles.");
        RuleForEach(x => x.Vehicles).ChildRules(vehicle =>
        {
            vehicle.RuleFor(v => v.VehicleId)
                .Must((v, id) => (id is null) != (v.New is null))
                .WithMessage("Give the vehicle as one in the vehicle index or as a new one, not both.")
                .NotEqual(Guid.Empty).WithMessage("The vehicle is not a vehicle record.");
            vehicle.RuleFor(v => v.Ref)
                .NotEmpty().When(v => v.New is not null).WithMessage("A new vehicle needs a ref.")
                .MaximumLength(StartReportCommand.MaxRefLength);
            vehicle.RuleFor(v => v.Roles)
                .Must(roles => roles is null || roles.Count <= StartReportCommand.MaxRolesPerPerson)
                .WithMessage($"A vehicle has at most {StartReportCommand.MaxRolesPerPerson} roles on a report.")
                .Must(roles => roles is null || roles.All(r => r is not null && r.RoleId != Guid.Empty))
                .WithMessage("Role is required.")
                .Must(roles => Once(roles, r => (Guid?)r.RoleId))
                .WithMessage("Each role is given once for a vehicle.");
            vehicle.RuleFor(v => v.DifferentFromRefs)
                .Must(refs => refs is null || refs.Count <= StartReportCommand.MaxVehicles)
                .WithMessage("Too many entries are confirmed as different vehicles.");
        }).When(x => x.Vehicles is not null && x.Vehicles.All(v => v is not null));
        // A vehicle is on the report in a role, or as the property item that names it (a stolen vehicle), or both.
        RuleFor(x => x.Vehicles)
            .Must((x, list) => (list ?? []).All(v => v is null || v.Roles is { Count: > 0 }
                || (!string.IsNullOrEmpty(v.Ref) && (x.Property ?? []).Any(p => p is not null && p.VehicleRef == v.Ref))))
            .WithMessage("Give the vehicle's role on the report, or the property item that names it.");

        RuleFor(x => x.Property)
            .Must(list => list is null || list.All(p => p is not null))
            .WithMessage("Each entry of property is an item.")
            .Must(list => Once(list, p => p.Ref))
            .WithMessage("Each ref is used once in a request.")
            .Must(list => Once(list, p => p.PropertyItemId))
            .WithMessage("Each item in the property index is given once, with all its roles.")
            .Must(list => Once(list, p => p.VehicleRef))
            .WithMessage("A vehicle is named by one property item of a request.");
        RuleForEach(x => x.Property).ChildRules(item =>
        {
            item.RuleFor(p => p.PropertyItemId)
                .Must((p, id) => (id is null) != (p.New is null))
                .WithMessage("Give the item as one in the property index or as a new one, not both.")
                .NotEqual(Guid.Empty).WithMessage("The item is not a property item.");
            item.RuleFor(p => p.Ref)
                .NotEmpty().When(p => p.New is not null).WithMessage("A new item needs a ref.")
                .MaximumLength(StartReportCommand.MaxRefLength);
            item.RuleFor(p => p.New!.Details).NotNull().When(p => p.New is not null).WithMessage("Describe the item.");
            item.RuleFor(p => p.VehicleRef)
                .Null().When(p => p.New is null).WithMessage("Only a new item names a vehicle of the request.")
                .Must((p, _) => p.New?.Details?.VehicleId is null).When(p => p.VehicleRef is not null)
                .WithMessage("Name the item's vehicle by its ref or by its id, not both.");
            item.RuleFor(p => p.Roles)
                .NotEmpty().WithMessage("Give the item's role on the report.")
                .Must(roles => roles is null || roles.Count <= StartReportCommand.MaxRolesPerPerson)
                .WithMessage($"An item has at most {StartReportCommand.MaxRolesPerPerson} roles on a report.")
                .Must(roles => roles is null || roles.All(r => r is not null && r.RoleId != Guid.Empty))
                .WithMessage("Role is required.")
                .Must(roles => Once(roles, r => (Guid?)r.RoleId))
                .WithMessage("Each role is given once for an item.");
            item.RuleFor(p => p.DifferentFromRefs)
                .Must(refs => refs is null || refs.Count <= StartReportCommand.MaxItems)
                .WithMessage("Too many entries are confirmed as different items.");
        }).When(x => x.Property is not null && x.Property.All(p => p is not null));
        RuleFor(x => x.Property)
            .Must((x, list) => (list ?? []).All(p => p?.VehicleRef is null || Named(x.Vehicles, v => v.Ref, p.VehicleRef)))
            .WithMessage("The item names a vehicle that is not in the request.")
            .Must((x, list) => (list ?? []).SelectMany(p => p?.Roles ?? []).All(r => r?.OwnerRef is null || (r.Facts?.OwnerNameId is null && Named(x.People, p => p.Ref, r.OwnerRef))))
            .WithMessage("An item's owner is a person of the request by ref, or a name record by id, not both.");
        RuleFor(x => x.Vehicles)
            .Must((x, list) => (list ?? []).SelectMany(v => v?.Roles ?? []).All(r => r is null
                || ((r.OwnerRef is null || (r.Facts?.OwnerNameId is null && Named(x.People, p => p.Ref, r.OwnerRef)))
                    && (r.DriverRef is null || (r.Facts?.DriverNameId is null && Named(x.People, p => p.Ref, r.DriverRef))))))
            .WithMessage("A vehicle's owner or driver is a person of the request by ref, or a name record by id, not both.");
    }

    /// <summary>The offenses, offenders and victims, the family violence section and the list of filled-in answers (4.13 PR 9b).</summary>
    private void StateAnswers()
    {
        RuleFor(x => x.Offenses)
            .Must(list => list is null || list.All(o => o is not null))
            .WithMessage("Each entry of offenses is an offense.")
            .Must(list => Once(list, o => o.Ref))
            .WithMessage("Each ref is used once in a request.");
        RuleForEach(x => x.Offenses).ChildRules(offense =>
            offense.RuleFor(o => o.Ref).MaximumLength(StartReportCommand.MaxRefLength))
            .When(x => x.Offenses is not null && x.Offenses.All(o => o is not null));

        RuleFor(x => x.Offenders)
            .Must(list => list is null || list.All(o => o is not null))
            .WithMessage("Each entry of offenders is an offender.")
            .Must(list => Once(list, o => o.Ref))
            .WithMessage("Each ref is used once in a request.")
            .Must((x, list) => !x.UnknownOffender || list is not { Count: > 0 })
            .WithMessage("The unknown offender (00) is recorded only when nothing is known of any offender.")
            .Must((x, list) => (list ?? []).All(o => o?.PersonRef is null || (o.Details?.NameId is null && Named(x.People, p => p.Ref, o.PersonRef))))
            .WithMessage("An offender is a person of the request by ref, or a name record by id, not both.");
        RuleForEach(x => x.Offenders).ChildRules(offender =>
            offender.RuleFor(o => o.Ref).MaximumLength(StartReportCommand.MaxRefLength))
            .When(x => x.Offenders is not null && x.Offenders.All(o => o is not null));

        RuleFor(x => x.Victims)
            .Must(list => list is null || list.All(v => v is not null && v.Details is not null))
            .WithMessage("Each entry of victims is a victim, with its details.")
            .Must(list => Once(list, v => v.Ref))
            .WithMessage("Each ref is used once in a request.")
            .Must((x, list) => (list ?? []).All(v => v?.PersonRef is null || (v.Details?.NameId is null && Named(x.People, p => p.Ref, v.PersonRef))))
            .WithMessage("A victim is a person or organization of the request by ref, or a name record by id, not both.")
            .Must(list => (list ?? []).All(v => v?.Details?.Relationships is not { Count: > 0 }))
            .WithMessage("Give a victim's relationships to the offenders of the request in relationships, by the offender's ref.")
            .Must((x, list) => (list ?? []).All(v => v is null || ((v.Relationships?.Count ?? 0) <= IncidentVictim.MaxRelationships
                && (v.Relationships ?? []).All(r => r is not null && !string.IsNullOrWhiteSpace(r.Code) && Named(x.Offenders, o => o.Ref, r.OffenderRef))
                && Once(v.Relationships, r => r.OffenderRef))))
            .WithMessage("Each relationship names an offender of the request once, by ref, with its code (DE 35).");
        RuleForEach(x => x.Victims).ChildRules(victim =>
            victim.RuleFor(v => v.Ref).MaximumLength(StartReportCommand.MaxRefLength))
            .When(x => x.Victims is not null && x.Victims.All(v => v is not null));

        RuleFor(x => x.FamilyViolence)
            .Must(section => section is null || section.Section is not null)
            .WithMessage("Send the section.")
            .Must(section => section?.Section?.Victims is null)
            .WithMessage("Give the section's victims in victims, each by the person's ref and role.")
            .Must((x, section) => (section?.Victims ?? []).All(v => v is not null && v.RoleId != Guid.Empty
                && (x.People ?? []).Any(p => p is not null && !string.IsNullOrEmpty(p.Ref) && p.Ref == v.PersonRef
                                             && (p.Roles ?? []).Any(r => r is not null && r.RoleId == v.RoleId))))
            .WithMessage("Each victim of the section is a person of the request, by ref, in one of the roles the request gives them.")
            .Must(section => Once(section?.Victims, v => v.PersonRef + "/" + v.RoleId))
            .WithMessage("Each victim of the section is given once.");

        RuleFor(x => x.FilledAnswers)
            .Must(list => list is null || list.All(a => a is not null && FilledAnswerRules.Find(a.Answer) is not null && Enum.IsDefined(a.Kind)))
            .WithMessage("Each filled-in answer names an answer the entry page fills in, and how it was filled in.")
            .Must(list => Once(list, a => $"{a.Answer}/{a.Ref}/{a.ChargeId}"))
            .WithMessage("Each filled-in answer is listed once.");
        RuleForEach(x => x.FilledAnswers).Custom((answer, context) =>
        {
            if (answer is null || FilledAnswerRules.Find(answer.Answer) is not { } rule)
                return;
            var request = context.InstanceToValidate;
            var problem = rule.On switch
            {
                FilledAnswerEntry.Offense when !Named(request.Offenses, o => o.Ref, answer.Ref) => "The answer names an offense that is not in the request.",
                FilledAnswerEntry.Victim when !Named(request.Victims, v => v.Ref, answer.Ref) => "The answer names a victim that is not in the request.",
                FilledAnswerEntry.UnknownOffender when !request.UnknownOffender => "The request has no unknown offender (00).",
                FilledAnswerEntry.ChargeLink when answer.ChargeId is not { } chargeId || !(request.ChargeIds ?? []).Contains(chargeId) =>
                    "The answer names a charge that is not in the request.",
                FilledAnswerEntry.Report or FilledAnswerEntry.UnknownOffender when answer.Ref is not null => "This answer is the report's own: it names no entry.",
                _ => null,
            };
            if (problem is null && rule.On != FilledAnswerEntry.ChargeLink && string.IsNullOrWhiteSpace(answer.Value))
                problem = "Give the value that was filled in.";
            // A charge is named by chargeId, and its value is that id: another one names another charge.
            if (problem is null && rule.On == FilledAnswerEntry.ChargeLink && !string.IsNullOrWhiteSpace(answer.Value)
                && !(Guid.TryParse(answer.Value, out var named) && named == answer.ChargeId))
                problem = "A charge is named in chargeId. Leave its value out, or give the same id.";
            if (problem is null && (answer.Value?.Length ?? 0) > IncidentFilledAnswer.ValueMaxLength)
                problem = "That is not a value the answer takes.";
            if (problem is not null)
                context.AddFailure(problem);
        });
    }

    /// <summary>Whether each entry's key, where it has one, is in the list once.</summary>
    private static bool Once<T, TKey>(IEnumerable<T>? list, Func<T, TKey?> key)
    {
        var keys = (list ?? []).Where(e => e is not null).Select(key).Where(k => k is not null && !(k is string text && text.Length == 0)).ToList();
        return keys.Distinct().Count() == keys.Count;
    }

    private static bool Named<T>(IEnumerable<T>? list, Func<T, string?> refOf, string? named) =>
        !string.IsNullOrEmpty(named) && (list ?? []).Any(e => e is not null && string.Equals(refOf(e), named, StringComparison.Ordinal));

    private static IEnumerable<string> Refs(IReadOnlyList<StartReportPerson>? people) =>
        (people ?? []).Where(p => !string.IsNullOrEmpty(p?.Ref)).Select(p => p.Ref!);

    private static IEnumerable<Guid> Ids(IReadOnlyList<StartReportPerson>? people) =>
        (people ?? []).Where(p => p?.NameId is not null).Select(p => p.NameId!.Value);
}
