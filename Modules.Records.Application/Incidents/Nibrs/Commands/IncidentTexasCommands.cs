using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs.Commands;

/// <summary>
/// The server gate for the Texas DPS NIBRS addendum (roadmap 1.2): an agency whose state profile has
/// no addendum is refused, whatever the screen offers (the pattern of <c>DpsListAvailability</c>).
/// </summary>
public static class TexasNibrsAvailability
{
    /// <summary>
    /// The refusal's code. The HTTP API answers it as a 404 (specification, "API changes"): the Texas segments do
    /// not exist for an agency outside Texas.
    /// </summary>
    public const string UnavailableCode = "nibrs.texas.unavailable";

    internal static async Task EnsureAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var state = (await AgencyNibrsSettings.GetAsync(db, agencyId, cancellationToken)).State;
        if (!state.HasTexasNibrsAddendum)
        {
            throw new DomainException(UnavailableCode,
                $"The family violence, drug seizure and sexual assault segments are part of the Texas DPS NIBRS addendum and apply only to Texas agencies. "
                + $"This agency's state is {state.Name} (setting {ConfigurationKeys.AgencyState}).");
        }
    }
}

/// <summary>
/// Sets the Texas family violence indicator (DPS T2) for an incident, overriding the value derived
/// from its relationships; null returns to the derived value. Texas agencies only.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SetTexasFamilyViolenceCommand(Guid IncidentId, bool? FamilyViolence) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class SetTexasFamilyViolenceValidator : AbstractValidator<SetTexasFamilyViolenceCommand>
{
    public SetTexasFamilyViolenceValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class SetTexasFamilyViolenceHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext context)
    : IRequestHandler<SetTexasFamilyViolenceCommand>
{
    public async Task Handle(SetTexasFamilyViolenceCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        await TexasNibrsAvailability.EnsureAsync(db, incident.AgencyId, cancellationToken);
        incident.SetTexasFamilyViolence(request.FamilyViolence, context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Replaces the incident's Texas drug seizure data (DPS Segment 8; roadmap 1.10N, D17 and D16): marijuana fields and gardens,
/// clandestine labs and precursor chemicals; null or nothing entered clears it. Texas agencies only. Segment 8's drug
/// overflow is not entered here: it comes from the report's seized drugs (D19). Under the incident's lock and lifecycle rules,
/// and the review freeze, as every segment edit.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SetTexasDrugSeizureCommand(Guid IncidentId, TexasDrugSeizure? Seizure) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <summary>
/// The field errors of a drug seizure the save refuses (<see cref="TexasDrugSeizure.Normalized"/>), so a client sees them
/// on their fields: T-830, T-831, T-836 and T-837 for the fields and gardens, T-838 and T-839 for the labs, T-832 to T-835
/// and T-883 for the precursors.
/// </summary>
public sealed class SetTexasDrugSeizureValidator : AbstractValidator<SetTexasDrugSeizureCommand>
{
    public SetTexasDrugSeizureValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        When(x => x.Seizure is not null, () =>
        {
            RuleFor(x => x.Seizure!.MarijuanaFieldType).InclusiveBetween(1, TexasNibrsCodes.MarijuanaFieldType.Codes.Count)
                .When(x => x.Seizure!.MarijuanaFieldType is not null)
                .WithMessage("The type of marijuana field or garden is 1 Gardens, 2 Wild Fields, 3 Cultivated Fields or 4 Greenhouses.");
            RuleFor(x => x.Seizure!.MarijuanaFieldCount).InclusiveBetween(1, TexasNibrsCodes.MaxSeizureCount)
                .When(x => x.Seizure!.MarijuanaFieldCount is not null)
                .WithMessage("The number of marijuana fields or gardens seized is 1 to 9.");
            RuleFor(x => x.Seizure!.MarijuanaFieldCount)
                .Must((x, count) => x.Seizure!.MarijuanaFieldType is null == count is null)
                .WithMessage("Enter the type of marijuana field or garden and how many were seized together, or neither.");

            RuleFor(x => x.Seizure!.MethamphetamineLabs).Must(BeALabCount).WithMessage(LabCountMessage);
            RuleFor(x => x.Seizure!.AmphetamineLabs).Must(BeALabCount).WithMessage(LabCountMessage);
            RuleFor(x => x.Seizure!.P2pLabs).Must(BeALabCount).WithMessage(LabCountMessage);
            RuleFor(x => x.Seizure!.PcpLabs).Must(BeALabCount).WithMessage(LabCountMessage);
            RuleFor(x => x.Seizure!.CrackCocaineLabs).Must(BeALabCount).WithMessage(LabCountMessage);
            RuleFor(x => x.Seizure!.OtherLabs).Must(BeALabCount).WithMessage(LabCountMessage);

            // A client that sends null for the list means none; refuse it here rather than read it as a clear.
            RuleFor(x => x.Seizure!.Precursors).Cascade(CascadeMode.Stop)
                .NotNull().WithMessage("Send the precursor chemicals as a list, empty for none.")
                .Must(p => p.Count <= TexasNibrsCodes.MaxPrecursors)
                .WithMessage($"Enter up to {TexasNibrsCodes.MaxPrecursors} precursor chemicals, one per measurement.")
                .Must(p => p.Where(c => c is not null).Select(c => Measurement(c.Measurement)).Distinct(StringComparer.Ordinal).Count()
                           == p.Count(c => c is not null))
                .WithMessage("Enter each precursor measurement once, with the total measured in it.");
            When(x => x.Seizure!.Precursors is not null, () =>
                RuleForEach(x => x.Seizure!.Precursors)
                    .NotNull().WithMessage("Each precursor chemical needs a quantity and a measurement.")
                    .SetValidator(new TexasPrecursorChemicalValidator()));
        });
    }

    private const string LabCountMessage = "The number of clandestine labs seized for a drug type is 1 to 9; leave it blank when none were.";

    private static bool BeALabCount(int? count) => count is null or (>= 1 and <= TexasNibrsCodes.MaxSeizureCount);

    internal static string Measurement(string? value) => value?.Trim().ToUpperInvariant() ?? string.Empty;
}

/// <summary>One precursor chemical's fields (T-832 to T-835), each refused on its own field.</summary>
internal sealed class TexasPrecursorChemicalValidator : AbstractValidator<TexasPrecursorChemical>
{
    public TexasPrecursorChemicalValidator()
    {
        RuleFor(x => x.Quantity).InclusiveBetween(1, TexasNibrsCodes.MaxPrecursorQuantity)
            .WithMessage("A precursor chemical's quantity is a whole number, 1 to 9,999,999. For more, use a larger unit.");
        RuleFor(x => x.Measurement).Must(m => TexasNibrsCodes.PrecursorMeasurement.Contains(SetTexasDrugSeizureValidator.Measurement(m)))
            .WithMessage("A precursor chemical's measurement is GM, KG, OZ, LB, ML, LT, FO or GL.");
    }
}

public sealed class SetTexasDrugSeizureHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext context)
    : IRequestHandler<SetTexasDrugSeizureCommand>
{
    public async Task Handle(SetTexasDrugSeizureCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        await TexasNibrsAvailability.EnsureAsync(db, incident.AgencyId, cancellationToken);
        incident.SetTexasDrugSeizure(request.Seizure, context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>Adds a Texas sexual assault (DPS Segment 9) line to an incident. Texas agencies only. Returns the line's id.</summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record AddTexasSexOffenseCommand(Guid IncidentId, TexasSexOffenseLine Line) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <summary>Changes a Texas sexual assault line.</summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record UpdateTexasSexOffenseCommand(Guid IncidentId, Guid LineId, TexasSexOffenseLine Line) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <summary>Removes a Texas sexual assault line.</summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record RemoveTexasSexOffenseCommand(Guid IncidentId, Guid LineId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

internal sealed class TexasSexOffenseLineValidator : AbstractValidator<TexasSexOffenseLine>
{
    public TexasSexOffenseLineValidator()
    {
        RuleFor(x => x.VictimSequenceNumber).InclusiveBetween(1, TexasNibrsCodes.MaxVictimSequence)
            .WithMessage("A Segment 9 victim is numbered 001 to 999.");
        RuleFor(x => x.OffenderSequenceNumber).InclusiveBetween(0, TexasNibrsCodes.MaxOffenderSequence)
            .WithMessage("A Segment 9 offender is numbered 00 (unknown) to 99.");
        RuleFor(x => x.Codes).Cascade(CascadeMode.Stop).NotNull().Must(c => c.Count is >= 1 and <= TexasNibrsCodes.MaxSexOffenseCodes)
            .WithMessage("Choose one to ten Texas sex offense codes.");
        RuleForEach(x => x.Codes).Must(c => TexasNibrsCodes.SexOffense.Contains(c?.Trim()))
            .WithMessage("Texas sex offense codes are 01 to 09.");

        // A client that sends null for a list means none; refuse it here rather than fail in the save.
        When(x => x.Extended is not null, () =>
        {
            RuleFor(x => x.Extended!.Weapons).NotNull().WithMessage("Send the weapons as a list, empty for none.");
            RuleFor(x => x.Extended!.Injuries).NotNull().WithMessage("Send the injuries as a list, empty for none.");
            RuleFor(x => x.Extended!.OffenderSuspectedOfUsing).NotNull().WithMessage("Send what the offender was suspected of using as a list, empty for none.");
            RuleFor(x => x.Extended!.BiasMotivations).NotNull().WithMessage("Send the bias motivations as a list, empty for none.");
        });
    }
}

public sealed class AddTexasSexOffenseValidator : AbstractValidator<AddTexasSexOffenseCommand>
{
    public AddTexasSexOffenseValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.Line).NotNull().SetValidator(new TexasSexOffenseLineValidator());
    }
}

public sealed class UpdateTexasSexOffenseValidator : AbstractValidator<UpdateTexasSexOffenseCommand>
{
    public UpdateTexasSexOffenseValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        RuleFor(x => x.Line).NotNull().SetValidator(new TexasSexOffenseLineValidator());
    }
}

public sealed class RemoveTexasSexOffenseValidator : AbstractValidator<RemoveTexasSexOffenseCommand>
{
    public RemoveTexasSexOffenseValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
    }
}

public sealed class AddTexasSexOffenseHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext context)
    : IRequestHandler<AddTexasSexOffenseCommand, Guid>
{
    public async Task<Guid> Handle(AddTexasSexOffenseCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        await TexasNibrsAvailability.EnsureAsync(db, incident.AgencyId, cancellationToken);
        var line = incident.AddTexasSexOffense(TexasSexOffensePrefill.Fill(incident, request.Line), context);
        await db.SaveChangesAsync(cancellationToken);
        return line.Id;
    }
}

public sealed class UpdateTexasSexOffenseHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext context)
    : IRequestHandler<UpdateTexasSexOffenseCommand>
{
    public async Task Handle(UpdateTexasSexOffenseCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        await TexasNibrsAvailability.EnsureAsync(db, incident.AgencyId, cancellationToken);
        incident.UpdateTexasSexOffense(request.LineId, TexasSexOffensePrefill.Fill(incident, request.Line), context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class RemoveTexasSexOffenseHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext context)
    : IRequestHandler<RemoveTexasSexOffenseCommand>
{
    public async Task Handle(RemoveTexasSexOffenseCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        await TexasNibrsAvailability.EnsureAsync(db, incident.AgencyId, cancellationToken);
        incident.RemoveTexasSexOffense(request.LineId, context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Blank fields of a line's extended block take the matching NIBRS victim's and offender's values
/// on save (specification section 3); what the officer entered is kept.
/// </summary>
internal static class TexasSexOffensePrefill
{
    public static TexasSexOffenseLine Fill(Incident incident, TexasSexOffenseLine line)
    {
        if (line.Extended is not { } e)
            return line;

        var victim = incident.Victims.FirstOrDefault(v => v.SequenceNumber == line.VictimSequenceNumber && v.IsPerson);
        var offender = incident.Offenders.FirstOrDefault(o => o.SequenceNumber == line.OffenderSequenceNumber && !o.IsUnknown);
        static string? Or(string? entered, string? stored) => string.IsNullOrWhiteSpace(entered) ? stored : entered;

        return line with
        {
            Extended = e with
            {
                VictimAge = Or(e.VictimAge, victim?.Age),
                VictimSex = Or(e.VictimSex, victim?.Sex),
                VictimRace = Or(e.VictimRace, victim?.Race),
                VictimEthnicity = Or(e.VictimEthnicity, victim?.Ethnicity),
                OffenderAge = Or(e.OffenderAge, offender?.Age),
                OffenderSex = Or(e.OffenderSex, offender?.Sex),
                OffenderRace = Or(e.OffenderRace, offender?.Race),
                OffenderEthnicity = Or(e.OffenderEthnicity, offender?.Ethnicity),
                Relationship = Or(e.Relationship,
                    victim?.RelationshipList.FirstOrDefault(r => r.OffenderSequenceNumber == line.OffenderSequenceNumber)?.Code),
            },
        };
    }
}
