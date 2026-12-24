using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.AddedFields;

/// <summary>A field the agency added to its incident reports (roadmap 4.11), as its administrators see it. It holds no answer.</summary>
/// <param name="AboutRole">The code of the role on a report whose people it is about; null for the event itself.</param>
/// <param name="AboutRoleName">What the agency calls that role now.</param>
/// <param name="AboutRoleActive">False when the agency has switched the role off since: the field goes on for whoever has it.</param>
/// <param name="Locked">Only people allowed to change locked fields change its answer.</param>
/// <param name="Restricted">Only people allowed to see restricted fields see it.</param>
/// <param name="Required">It must be filled in, on reports created after that was chosen.</param>
/// <param name="Edition">Named by a change, so that one made from an older copy is refused.</param>
public sealed record AddedFieldDto(
    Guid Id, string RecordType, string Name, string? Help, AddedFieldKind Kind, string? AboutRole, string? AboutRoleName, bool AboutRoleActive,
    bool Locked, bool Restricted, bool Required, bool Prints, bool IsActive, long Edition);

/// <summary>A role a person can have on a report, by its code and what the agency calls it.</summary>
public sealed record AddedFieldRoleDto(string Code, string Name);

/// <summary>The agency's fields in the order they show on a report, the roles one can be about, and the most an agency has.</summary>
public sealed record AddedFieldsDto(
    IReadOnlyList<AddedFieldDto> Fields, IReadOnlyList<AddedFieldRoleDto> Roles, int MaxActive, int MaxFields);

/// <summary>What was typed into a preview, checked: the form it would be stored in, or what is wrong; neither when nothing was typed.</summary>
public sealed record AddedFieldCheckDto(string? Stored, string? Problem);

/// <summary>Every field the agency added, switched-off ones too. A reference read: it holds no record.</summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Reference)]
public sealed record GetAddedFieldsQuery : IRequest<AddedFieldsDto>;

/// <summary>
/// Adds a field, switched off and after the others (no <paramref name="Id"/>), or changes one of the agency's own; another agency's is
/// not found. No report holds an answer yet, so everything can change. The name and the help are typed by an administrator, who is asked
/// never to put a person's name in them, and are scrubbed in the trail as typed text.
/// </summary>
/// <param name="ConfirmBuiltInName">
/// The administrator was told that the report has a field of that name already and wants this one too
/// (<see cref="SaveAddedFieldHandler.BuiltInNameCode"/>). Not asked again while the name stays.
/// </param>
/// <param name="Edition">The <see cref="AddedFieldDto.Edition"/> a change was made from: refused when the field has moved on. Null for a new one.</param>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record SaveAddedFieldCommand(
    Guid? Id,
    [property: AuditKeep] string RecordType,
    [property: AuditRedact(AuditMask.FreeText)] string Name,
    [property: AuditRedact(AuditMask.FreeText)] string? Help,
    AddedFieldKind? Kind,
    [property: AuditRedact(AuditMask.FreeText)] string? AboutRole,
    bool Locked,
    bool Restricted,
    bool Required,
    bool Prints,
    bool ConfirmBuiltInName = false,
    long? Edition = null) : IRequest<AddedFieldDto>
{
    internal AddedFieldRules ToRules() => new(Kind!.Value, AboutRole, Locked, Restricted, Required, Prints);
}

public sealed class SaveAddedFieldCommandValidator : AbstractValidator<SaveAddedFieldCommand>
{
    public SaveAddedFieldCommandValidator()
    {
        RuleFor(c => c.Id).NotEqual(Guid.Empty).When(c => c.Id is not null);
        RuleFor(c => c.RecordType).Equal(AddedFieldLimits.IncidentRecordType).WithMessage("A field can be added to incidents only.");
        RuleFor(c => c.Name).Custom((name, context) => Refuse(context, AddedFieldLimits.NameRefusal(name)));
        RuleFor(c => c.Help).Custom((help, context) => Refuse(context, AddedFieldLimits.HelpRefusal(help)));
        RuleFor(c => c.Kind).NotNull().IsInEnum().WithMessage("Choose what kind of answer the field takes.");
        RuleFor(c => c.AboutRole).NotEmpty().When(c => c.AboutRole is not null).WithMessage("Name the role, or leave it out for the event itself.");
        RuleFor(c => c.Required).Equal(false).When(c => c.Locked || c.Restricted).WithMessage(AddedField.RequiredRefusal);
        RuleFor(c => c.Edition).IsTheEditionOf(c => c.Id is not null);
    }

    private static void Refuse(ValidationContext<SaveAddedFieldCommand> context, string? refusal)
    {
        if (refusal is not null)
            context.AddFailure(refusal);
    }
}

/// <summary>Switches a field on, once its preview has been looked at, or off, which is how one is retired.</summary>
/// <param name="Edition">The edition that was looked at: refused when somebody has changed the field since.</param>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record SetAddedFieldActiveCommand(Guid Id, bool IsActive, long? Edition) : IRequest<AddedFieldDto>;

public sealed class SetAddedFieldActiveCommandValidator : AbstractValidator<SetAddedFieldActiveCommand>
{
    public SetAddedFieldActiveCommandValidator()
    {
        RuleFor(c => c.Id).NotEmpty();
        RuleFor(c => c.Edition).IsTheEditionOf(_ => true);
    }
}

/// <summary>Puts the agency's fields in another order. It names each of them once; a list another change has made out of date is refused.</summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record SetAddedFieldOrderCommand(IReadOnlyList<Guid> FieldIds) : IRequest<AddedFieldsDto>;

public sealed class SetAddedFieldOrderCommandValidator : AbstractValidator<SetAddedFieldOrderCommand>
{
    public SetAddedFieldOrderCommandValidator() =>
        RuleFor(c => c.FieldIds)
            // No most: two saves at one moment can leave an agency with a field over the limit, and it must still be able to order them.
            .Must(ids => ids is { Count: > 0 } && ids.Distinct().Count() == ids.Count)
            .WithMessage("Name each of the agency's fields once, in the order they should show.");
}

/// <summary>
/// Deletes a field and its wording for good; its name is free again. While no report can hold an answer nothing is lost but the
/// definition, and the change row keeps its name.
/// </summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record DeleteAddedFieldCommand(Guid Id, long? Edition) : IRequest;

public sealed class DeleteAddedFieldCommandValidator : AbstractValidator<DeleteAddedFieldCommand>
{
    public DeleteAddedFieldCommandValidator()
    {
        RuleFor(c => c.Id).NotEmpty();
        RuleFor(c => c.Edition).IsTheEditionOf(_ => true);
    }
}

/// <summary>
/// Checks what was typed into a field's preview by the rules a real answer meets (D4) and keeps it nowhere: not in a table, and not in
/// the trail, which records a reference read only where the agency asked for those, and then without what was asked.
/// </summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Reference)]
public sealed record CheckAddedFieldValueQuery(AddedFieldKind? Kind, [property: AuditRedact(AuditMask.Omit)] string? Value) : IRequest<AddedFieldCheckDto>;

public sealed class CheckAddedFieldValueQueryValidator : AbstractValidator<CheckAddedFieldValueQuery>
{
    /// <summary>Longer than any answer of any kind, so what is too long for its kind is told by the kind's own rule.</summary>
    public const int ValueMaxLength = 200;

    public CheckAddedFieldValueQueryValidator()
    {
        RuleFor(q => q.Kind).NotNull().IsInEnum().WithMessage("Choose what kind of answer the field takes.");
        RuleFor(q => q.Value).MaximumLength(ValueMaxLength).WithMessage($"An answer is at most {ValueMaxLength} characters.");
    }
}

internal static class AddedFieldRequestRules
{
    /// <summary>A change names the edition it was made from; a new field has none.</summary>
    public static void IsTheEditionOf<T>(this IRuleBuilderInitial<T, long?> rule, Func<T, bool> isAChange) =>
        rule.NotNull().When(isAChange).WithMessage("Say which edition of the field was changed.");
}

/// <summary>What the handlers of added fields share: whose agency, the field by its id, and what a refused save says.</summary>
internal static class AddedFieldStore
{
    /// <summary>The agency the request works in, where the fields are switched on (<see cref="AddedFieldsAvailability"/>).</summary>
    public static async Task<Guid> AgencyAsync(IApplicationDbContext db, ITenantProvider tenant, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        await AddedFieldsAvailability.EnsureAsync(db, agencyId, cancellationToken);
        return agencyId;
    }

    /// <summary>The agency's fields with their wordings, in the order they show.</summary>
    public static IQueryable<AddedField> InOrder(IApplicationDbContext db, Guid agencyId) =>
        // Two added at one moment may stand on one place; the id then settles it, the same way each time.
        db.AddedFields.Include(f => f.Versions)
            .Where(f => f.AgencyId == agencyId && f.RecordType == AddedFieldLimits.IncidentRecordType)
            .OrderBy(f => f.Position).ThenBy(f => f.CreatedAt).ThenBy(f => f.Id);

    public static async Task<AddedField> LoadAsync(IApplicationDbContext db, Guid agencyId, Guid id, long? edition, CancellationToken cancellationToken)
    {
        // Another agency's field is not found, not refused.
        var field = await db.AddedFields.Include(f => f.Versions).FirstOrDefaultAsync(f => f.Id == id && f.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException("Added field not found.");
        return field.Version == edition ? field : throw Stale();
    }

    /// <summary>Saves a change; one that meets another's of the same field is refused as one made from an older copy is.</summary>
    public static async Task SaveAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Stale();
        }
    }

    private static RecordVersionConflictException Stale() => new("added field");

    public static async Task<AddedFieldDto> ToDtoAsync(IApplicationDbContext db, AddedField field, CancellationToken cancellationToken) =>
        ToDto(field, field.AboutRole is null ? [] : await RolesAsync(db, field.AgencyId, cancellationToken));

    public static AddedFieldDto ToDto(AddedField field, IReadOnlyList<Role> roles)
    {
        var role = roles.FirstOrDefault(r => r.Code == field.AboutRole);
        return new AddedFieldDto(
            field.Id, field.RecordType, field.Name, field.Wording.Help, field.Kind, field.AboutRole, role?.Name ?? field.AboutRole, role?.IsActive ?? false,
            field.IsLocked, field.IsRestricted, field.RequiredFromUtc is not null, field.Prints, field.IsActive, field.Version);
    }

    internal sealed record Role(string Code, string Name, bool IsActive);

    /// <summary>The roles a person can have on a report of the agency, switched-off ones too, in the agency's order.</summary>
    public static async Task<IReadOnlyList<Role>> RolesAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.NameInvolvementRole)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Label)
            .Select(p => new Role(p.Value, p.Label, p.IsActive))
            .ToListAsync(cancellationToken);

    public static async Task<AddedFieldsDto> ListAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var fields = await InOrder(db, agencyId).AsNoTracking().ToListAsync(cancellationToken);
        var roles = await RolesAsync(db, agencyId, cancellationToken);
        return new AddedFieldsDto(
            fields.Select(f => ToDto(f, roles)).ToList(),
            roles.Where(r => r.IsActive).Select(r => new AddedFieldRoleDto(r.Code, r.Name)).ToList(),
            AddedFieldLimits.MaxActive, AddedFieldLimits.MaxPerAgency);
    }
}

public sealed class GetAddedFieldsHandler(IApplicationDbContext db, ITenantProvider tenant, ISender sender)
    : IRequestHandler<GetAddedFieldsQuery, AddedFieldsDto>
{
    public async Task<AddedFieldsDto> Handle(GetAddedFieldsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = await AddedFieldStore.AgencyAsync(db, tenant, cancellationToken);
        // An agency that has never opened the list of roles is given its defaults, as every picklist is on first use.
        if (!await db.PicklistItems.AnyAsync(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.NameInvolvementRole, cancellationToken))
            await sender.Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.NameInvolvementRole), cancellationToken);
        return await AddedFieldStore.ListAsync(db, agencyId, cancellationToken);
    }
}

public sealed class SaveAddedFieldHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? clock = null)
    : IRequestHandler<SaveAddedFieldCommand, AddedFieldDto>
{
    /// <summary>The report has a field of that name: nothing is saved until the administrator says they want this one too.</summary>
    public const string BuiltInNameCode = "added-field.built-in-name";

    public async Task<AddedFieldDto> Handle(SaveAddedFieldCommand request, CancellationToken cancellationToken)
    {
        var agencyId = await AddedFieldStore.AgencyAsync(db, tenant, cancellationToken);
        var field = request.Id is { } id ? await AddedFieldStore.LoadAsync(db, agencyId, id, request.Edition, cancellationToken) : null;

        // A role the agency has switched off since stays with a field that has it, and is given to none.
        if (request.AboutRole is { } code && code != field?.AboutRole)
            await EnsureRoleAsync(agencyId, code, cancellationToken);

        var folded = AddedFieldLimits.Fold(request.Name);
        if (folded != field?.FoldedName)
        {
            if (await IsTakenAsync(agencyId, folded, request.Id, cancellationToken))
                throw Taken();
            if (!request.ConfirmBuiltInName && BuiltInIncidentFields.Find(request.Name, await StateAsync(agencyId, cancellationToken)) is { } builtIn)
                throw new DomainException(BuiltInNameCode,
                    $"Every incident report already has \"{builtIn.Label}\", under {builtIn.Section}. Use that one, or say that you want a field of your own as well.");
        }

        var nowUtc = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        if (field is not null)
        {
            field.Update(request.Name, request.Help, request.ToRules(), nowUtc);
        }
        else
        {
            var places = await db.AddedFields.Where(f => f.AgencyId == agencyId && f.RecordType == request.RecordType)
                .Select(f => f.Position).ToListAsync(cancellationToken);
            if (places.Count >= AddedFieldLimits.MaxPerAgency)
                throw Refused(nameof(request.Name), $"An agency keeps at most {AddedFieldLimits.MaxPerAgency} added fields. Delete one that is no longer used.");
            field = AddedField.Create(
                tenant.GetJurisdictionId(), agencyId, request.Name, request.Help, request.ToRules(), places.Append(0).Max() + 1, nowUtc);
            db.AddedFields.Add(field);
        }

        try
        {
            await AddedFieldStore.SaveAsync(db, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The same name given to two at one moment (the unique index): the first one has it.
            if (!await IsTakenAsync(agencyId, folded, field.Id, cancellationToken))
                throw;
            throw Taken();
        }
        return await AddedFieldStore.ToDtoAsync(db, field, cancellationToken);
    }

    private async Task<StateProfile> StateAsync(Guid agencyId, CancellationToken cancellationToken) =>
        StateProfile.FromConfigValue((await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.AgencyState));

    private async Task EnsureRoleAsync(Guid agencyId, string code, CancellationToken cancellationToken)
    {
        if (!(await AddedFieldStore.RolesAsync(db, agencyId, cancellationToken)).Any(r => r.Code == code && r.IsActive))
            throw Refused(nameof(SaveAddedFieldCommand.AboutRole), "Choose one of the roles that are switched on in the agency's list of roles on a report.");
    }

    private Task<bool> IsTakenAsync(Guid agencyId, string folded, Guid? but, CancellationToken cancellationToken) =>
        db.AddedFields.AsNoTracking().AnyAsync(
            f => f.AgencyId == agencyId && f.RecordType == AddedFieldLimits.IncidentRecordType && f.FoldedName == folded && f.Id != but, cancellationToken);

    private static ValidationException Taken() => Refused(nameof(SaveAddedFieldCommand.Name),
        "The agency has a field of this name already, switched on or off. Choose another name, or change that one.");

    private static ValidationException Refused(string property, string message) => new([new ValidationFailure(property, message)]);
}

public sealed class SetAddedFieldActiveHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<SetAddedFieldActiveCommand, AddedFieldDto>
{
    public async Task<AddedFieldDto> Handle(SetAddedFieldActiveCommand request, CancellationToken cancellationToken)
    {
        var agencyId = await AddedFieldStore.AgencyAsync(db, tenant, cancellationToken);
        var field = await AddedFieldStore.LoadAsync(db, agencyId, request.Id, request.Edition, cancellationToken);
        if (request.IsActive && !field.IsActive
            && await db.AddedFields.CountAsync(f => f.AgencyId == agencyId && f.RecordType == field.RecordType && f.IsActive, cancellationToken) >= AddedFieldLimits.MaxActive)
        {
            throw new ValidationException([new ValidationFailure(nameof(SetAddedFieldActiveCommand.IsActive),
                $"An agency has at most {AddedFieldLimits.MaxActive} added fields switched on at once. Switch one off first.")]);
        }
        field.SetActive(request.IsActive);
        await AddedFieldStore.SaveAsync(db, cancellationToken);
        return await AddedFieldStore.ToDtoAsync(db, field, cancellationToken);
    }
}

public sealed class SetAddedFieldOrderHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<SetAddedFieldOrderCommand, AddedFieldsDto>
{
    public async Task<AddedFieldsDto> Handle(SetAddedFieldOrderCommand request, CancellationToken cancellationToken)
    {
        var agencyId = await AddedFieldStore.AgencyAsync(db, tenant, cancellationToken);
        var fields = await AddedFieldStore.InOrder(db, agencyId).ToListAsync(cancellationToken);
        if (!fields.Select(f => f.Id).ToHashSet().SetEquals(request.FieldIds))
            throw new RecordVersionConflictException("list of added fields", "A field was added or deleted since the list was read. Look at the order as it is now, then save it again.");
        AddedField.PutInOrder(fields, request.FieldIds);
        await AddedFieldStore.SaveAsync(db, cancellationToken);
        return await AddedFieldStore.ListAsync(db, agencyId, cancellationToken);
    }
}

public sealed class DeleteAddedFieldHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<DeleteAddedFieldCommand>
{
    public async Task Handle(DeleteAddedFieldCommand request, CancellationToken cancellationToken)
    {
        var agencyId = await AddedFieldStore.AgencyAsync(db, tenant, cancellationToken);
        var field = await AddedFieldStore.LoadAsync(db, agencyId, request.Id, request.Edition, cancellationToken);
        field.MarkDeleted();
        db.AddedFields.Remove(field);
        await AddedFieldStore.SaveAsync(db, cancellationToken);
    }
}

public sealed class CheckAddedFieldValueHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<CheckAddedFieldValueQuery, AddedFieldCheckDto>
{
    public async Task<AddedFieldCheckDto> Handle(CheckAddedFieldValueQuery request, CancellationToken cancellationToken)
    {
        await AddedFieldStore.AgencyAsync(db, tenant, cancellationToken);
        var (value, problem) = AddedFieldKinds.Read(request.Kind!.Value, request.Value);
        return new AddedFieldCheckDto(value?.ToString(), problem);
    }
}
