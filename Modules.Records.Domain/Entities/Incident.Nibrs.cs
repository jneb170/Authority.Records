using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The incident's NIBRS offense, victim and offender segments. They are part of the incident
/// aggregate, so the incident's lock and lifecycle rules apply to them as to the narrative fields:
/// a draft can be edited freely, an opened incident needs the editor's lock, and a voided or
/// archived one cannot change.
/// <para>
/// The methods here reject only data the FBI could never accept, whatever else is entered: unknown
/// codes, duplicates, too many values, references to offenses or offenders that do not exist,
/// and the shape of the unknown offender. Whether a field is required or allowed for a given
/// offense is reported by <c>NibrsIncidentCheck</c>, never enforced on save, so an officer can
/// save a half-finished report.
/// </para>
/// </summary>
public sealed partial class Incident
{
    private readonly List<IncidentOffense> _offenses = new();
    private readonly List<IncidentVictim> _victims = new();
    private readonly List<IncidentOffender> _offenders = new();

    public IReadOnlyList<IncidentOffense> Offenses => _offenses.OrderBy(o => o.AddedOnUtc).ThenBy(o => o.OffenseCode, StringComparer.Ordinal).ToList();
    public IReadOnlyList<IncidentVictim> Victims => _victims.OrderBy(v => v.SequenceNumber).ToList();
    public IReadOnlyList<IncidentOffender> Offenders => _offenders.OrderBy(o => o.SequenceNumber).ToList();

    // -------------------------------------------------------
    // Offenses
    // -------------------------------------------------------

    public IncidentOffense AddOffense(string offenseCode, IncidentOffenseDetails details, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var code = CheckOffenseCode(offenseCode);

        if (_offenses.Count >= IncidentOffense.MaxPerIncident)
        {
            throw new DomainException("nibrs.offense.too-many",
                $"An incident can report at most {IncidentOffense.MaxPerIncident} offenses.");
        }

        EnsureOffenseCodeNotUsed(code, exceptOffenseId: null);

        var offense = new IncidentOffense(Id, code, details, context.UserId, Clock.UtcNow);
        _offenses.Add(offense);
        RaiseNibrsChanged(IncidentNibrsSegments.Offense, offense.Id, IncidentNibrsChanges.Added, code, context);
        return offense;
    }

    /// <summary>
    /// Changes an offense's fields and, when <paramref name="offenseCode"/> differs, reclassifies
    /// it (13B to 13A, say). Victims connected to the old code stay connected to the new one.
    /// </summary>
    public void UpdateOffense(Guid offenseId, string offenseCode, IncidentOffenseDetails details, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var offense = FindOffense(offenseId);
        var code = CheckOffenseCode(offenseCode);
        EnsureOffenseCodeNotUsed(code, exceptOffenseId: offenseId);

        // The officer's own save: an answer on the offense that it changes leaves the list of filled-in answers (roadmap 4.13, entry by type, E13).
        var previousCode = offense.OffenseCode;
        ByTheOfficer(offense.Id, () =>
        {
            offense.Apply(details);
            // Reclassified by hand: the offense is no longer the one the type put on.
            if (code != previousCode)
                offense.Reclassify(code);
        });
        // The victims follow the new code, which none of them chose: a listed connection keeps its place on the list.
        if (code != previousCode)
            OnVictimsByTheReport(FilledAnswerRules.VictimOffenses, victim => victim.ReplaceOffenseCode(previousCode, code));

        RaiseNibrsChanged(IncidentNibrsSegments.Offense, offense.Id, IncidentNibrsChanges.Updated, code, context);
    }

    /// <summary>The refusal of a property answer other than 1 = None or 8 = Unknown.</summary>
    public const string PropertyLossCodeRefusal = "nibrs.offense.property-loss-code";

    /// <summary>The refusal of a property answer on an offense that does not use property.</summary>
    public const string PropertyLossNotUsedRefusal = "nibrs.offense.property-loss-not-used";

    /// <summary>The refusal of drug types not seized on anything but a 35A answered None (roadmap 1.10N, D10).</summary>
    public const string DrugsNotSeizedNotAllowedRefusal = "nibrs.offense.drugs-not-seized-not-allowed";

    /// <summary>The refusal of X = Over 3 Drug Types among the drug types not seized without two others (error 362).</summary>
    public const string DrugsNotSeizedOverThreeRefusal = "nibrs.offense.drugs-not-seized-over-three";

    /// <summary>
    /// Sets an offense's property answer (roadmap 1.10N, D8): 1 = None, 8 = Unknown, or null to clear it; and, for a 35A
    /// answered None, the drug types that were not seized (D10: up to three DE 20 codes, U once, no duplicates, X only with
    /// two others, error 362), replacing both. Refused for what the FBI could never accept: another loss value (the other
    /// loss types come from the report's property), an answer on an offense that does not use property (076), drug types
    /// on anything but a 35A answered None (365). Whether the offense's DE 7 allows the answer is the check's (081), as for
    /// every conditional rule. A change marks the Offense segment changed.
    /// </summary>
    public void SetOffensePropertyLoss(Guid offenseId, string? propertyLoss, IReadOnlyList<string>? drugTypesNotSeized, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var offense = FindOffense(offenseId);
        // The officer's own answer: once changed it is no longer a filled-in one (roadmap 4.13, entry by type, E13).
        ByTheOfficer(offense.Id, () => SetPropertyLoss(offense, propertyLoss, drugTypesNotSeized, context, raise: true));
    }

    /// <summary>The checks and the write of <see cref="SetOffensePropertyLoss"/>, for it and for an answer that follows the entries.</summary>
    private void SetPropertyLoss(IncidentOffense offense, string? propertyLoss, IReadOnlyList<string>? drugTypesNotSeized, IModificationContext context, bool raise)
    {
        var loss = string.IsNullOrWhiteSpace(propertyLoss) ? null : propertyLoss.Trim();

        if (loss is not null)
        {
            if (loss is not (NibrsCodes.LossNone or NibrsCodes.LossUnknown))
            {
                throw new DomainException(PropertyLossCodeRefusal,
                    "An offense's property answer is 1 = None or 8 = Unknown (DE 14). Stolen, seized and the other losses come from the report's property.");
            }

            if (!NibrsOffenseFields.UsesProperty(offense.OffenseCode))
            {
                throw new DomainException(PropertyLossNotUsedRefusal,
                    $"{offense.OffenseCode} {offense.Offense.Name} reports no property (error 076), so it takes no property answer.");
            }
        }

        var drugs = NibrsCodeRules.Many(NibrsCodes.DrugType, drugTypesNotSeized, NibrsPropertyDrugs.MaxReported)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (drugs.Count > 0)
        {
            if (offense.OffenseCode != NibrsPropertySegments.DrugViolations || loss != NibrsCodes.LossNone)
            {
                throw new DomainException(DrugsNotSeizedNotAllowedRefusal,
                    "Drug types that were not seized are given only on a 35A Drug/Narcotic Violations answered 1 = None (error 365). Seized drugs are the report's property.");
            }

            if (drugs.Contains(NibrsCodes.DrugOverThreeTypes) && drugs.Count < NibrsPropertyDrugs.MaxReported)
            {
                throw new DomainException(DrugsNotSeizedOverThreeRefusal,
                    "X = Over 3 Drug Types goes with the two most important drug types (error 362).");
            }
        }

        if (offense.PropertyLoss == loss && offense.DrugTypesNotSeizedCodes.SequenceEqual(drugs, StringComparer.Ordinal))
            return;

        offense.SetPropertyLoss(loss, drugs);
        if (raise)
            RaiseNibrsChanged(IncidentNibrsSegments.Offense, offense.Id, IncidentNibrsChanges.Updated, $"{offense.OffenseCode} property loss", context);
    }

    /// <summary>
    /// The incident's choice of the drug types reported first when more than three drug entries were seized (roadmap 1.10N,
    /// D7): up to two DE 20 codes, A to P or U, in the order they are reported, joined as the offense's multi-valued codes
    /// are; null to follow the agency's order (<see cref="ConfigurationKeys.NibrsDrugPriority"/>). Set by
    /// <see cref="SetNibrsDrugPriority"/>, never by the incident's save.
    /// </summary>
    public string? NibrsDrugPriority { get; private set; }

    public IReadOnlyList<string> NibrsDrugPriorityCodes => NibrsCodeRules.Split(NibrsDrugPriority);

    /// <summary>The refusal of a drug choice that is not up to two different drug types A to P or U.</summary>
    public const string DrugPriorityRefusal = "nibrs.drug-priority";

    /// <summary>
    /// Chooses the drug types reported first past three drug entries (roadmap 1.10N, D7), or clears the choice with none:
    /// up to two different codes, A to P or U (X is reported by itself). It changes only what an incident with more than
    /// three drug entries reports, but it is what the report says, so it is edited as a segment is (the lock, the
    /// lifecycle rules and the review freeze) and marks the Property segment changed.
    /// </summary>
    public void SetNibrsDrugPriority(IReadOnlyList<string>? drugTypes, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var codes = (drugTypes ?? [])
            .Select(c => c?.Trim().ToUpperInvariant())
            .Where(c => !string.IsNullOrEmpty(c))
            .Select(c => c!)
            .ToList();

        if (codes.Count > NibrsDrugPriorities.MaxIncidentChoice
            || codes.Any(c => !NibrsDrugPriorities.ReportableCodes.Contains(c))
            || codes.Distinct(StringComparer.Ordinal).Count() != codes.Count)
        {
            throw new DomainException(DrugPriorityRefusal,
                $"Choose up to {NibrsDrugPriorities.MaxIncidentChoice} different drug types, A to P or U, to report first (DE 20). X = Over 3 Drug Types is reported by itself.");
        }

        var value = codes.Count == 0 ? null : NibrsCodeRules.Join(codes);
        if (NibrsDrugPriority == value)
            return;

        NibrsDrugPriority = value;
        // The audit trail names the change, not the drugs (events hold no drug type): "Drugs reported first (DE 20) updated."
        RaiseNibrsChanged(IncidentNibrsSegments.Property, Id, IncidentNibrsChanges.Updated, "Drugs reported first (DE 20)", context);
    }

    /// <summary>Removes an offense and disconnects every victim from it.</summary>
    public void RemoveOffense(Guid offenseId, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var offense = FindOffense(offenseId);

        _offenses.Remove(offense);
        ForgetFilledAnswers(offense.Id);
        // Nobody chose what is left of a victim's connections: a listed one stays listed, with the value it now has.
        OnVictimsByTheReport(FilledAnswerRules.VictimOffenses, victim => victim.RemoveOffenseCode(offense.OffenseCode));

        RaiseNibrsChanged(IncidentNibrsSegments.Offense, offense.Id, IncidentNibrsChanges.Removed, offense.OffenseCode, context);
    }

    // -------------------------------------------------------
    // Victims
    // -------------------------------------------------------

    public IncidentVictim AddVictim(IncidentVictimDetails details, IModificationContext context)
    {
        EnsureCanEditNibrs(context);

        if (_victims.Count >= IncidentVictim.MaxPerIncident)
        {
            throw new DomainException("nibrs.victim.too-many",
                $"An incident can report at most {IncidentVictim.MaxPerIncident} victims.");
        }

        CheckVictimReferences(details, exceptVictimId: null);

        var sequence = _victims.Count == 0 ? 1 : _victims.Max(v => v.SequenceNumber) + 1;
        if (sequence > IncidentVictim.MaxPerIncident)
            sequence = FirstFreeSequence(_victims.Select(v => v.SequenceNumber), 1, IncidentVictim.MaxPerIncident);

        var victim = new IncidentVictim(Id, sequence, context.UserId, Clock.UtcNow);
        victim.Apply(details);
        _victims.Add(victim);

        RaiseNibrsChanged(IncidentNibrsSegments.Victim, victim.Id, IncidentNibrsChanges.Added, $"Victim {victim.SequenceLabel}", context);
        return victim;
    }

    public void UpdateVictim(Guid victimId, IncidentVictimDetails details, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var victim = FindVictim(victimId);
        CheckVictimReferences(details, exceptVictimId: victimId);

        // The officer's own save: an answer on the victim that it changes leaves the list of filled-in answers (roadmap 4.13, entry by type, E13).
        ByTheOfficer(victim.Id, () => victim.Apply(details));
        RaiseNibrsChanged(IncidentNibrsSegments.Victim, victim.Id, IncidentNibrsChanges.Updated, $"Victim {victim.SequenceLabel}", context);
    }

    /// <summary>Removes a victim. The other victims keep their numbers.</summary>
    public void RemoveVictim(Guid victimId, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var victim = FindVictim(victimId);

        _victims.Remove(victim);
        ForgetFilledAnswers(victim.Id);
        RaiseNibrsChanged(IncidentNibrsSegments.Victim, victim.Id, IncidentNibrsChanges.Removed, $"Victim {victim.SequenceLabel}", context);
    }

    // -------------------------------------------------------
    // Offenders
    // -------------------------------------------------------

    public IncidentOffender AddOffender(IncidentOffenderDetails details, IModificationContext context)
    {
        EnsureCanEditNibrs(context);

        if (_offenders.Any(o => o.IsUnknown))
        {
            throw new DomainException("nibrs.offender.unknown-exists",
                "This incident has the unknown offender (00), which means nothing is known about the offenders. "
                + "Remove it before adding a numbered offender (error 555).");
        }

        if (_offenders.Count >= IncidentOffender.MaxPerIncident)
        {
            throw new DomainException("nibrs.offender.too-many",
                $"An incident can report at most {IncidentOffender.MaxPerIncident} offenders.");
        }

        EnsureNameNotAlreadyOffender(details.NameId, exceptOffenderId: null);

        var sequence = _offenders.Count == 0 ? 1 : _offenders.Max(o => o.SequenceNumber) + 1;
        if (sequence > IncidentOffender.MaxPerIncident)
            sequence = FirstFreeSequence(_offenders.Select(o => o.SequenceNumber), 1, IncidentOffender.MaxPerIncident);

        var offender = new IncidentOffender(Id, sequence, context.UserId, Clock.UtcNow);
        offender.Apply(details);
        _offenders.Add(offender);

        RaiseNibrsChanged(IncidentNibrsSegments.Offender, offender.Id, IncidentNibrsChanges.Added, $"Offender {offender.SequenceLabel}", context);
        return offender;
    }

    /// <summary>
    /// Records that nothing is known about the offenders, not even how many there were: the single
    /// offender 00. Only possible when no offender has been entered.
    /// </summary>
    public IncidentOffender AddUnknownOffender(IModificationContext context)
    {
        EnsureCanEditNibrs(context);

        if (_offenders.Count > 0)
        {
            throw new DomainException("nibrs.offender.unknown-with-others",
                "The unknown offender (00) can only be used when no other offender is entered (error 555).");
        }

        var offender = new IncidentOffender(Id, IncidentOffender.UnknownSequenceNumber, context.UserId, Clock.UtcNow);
        _offenders.Add(offender);

        RaiseNibrsChanged(IncidentNibrsSegments.Offender, offender.Id, IncidentNibrsChanges.Added, "Offender 00 (unknown)", context);
        return offender;
    }

    public void UpdateOffender(Guid offenderId, IncidentOffenderDetails details, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var offender = FindOffender(offenderId);
        EnsureNameNotAlreadyOffender(details.NameId, exceptOffenderId: offenderId);

        offender.Apply(details);
        RaiseNibrsChanged(IncidentNibrsSegments.Offender, offender.Id, IncidentNibrsChanges.Updated, $"Offender {offender.SequenceLabel}", context);
    }

    /// <summary>Removes an offender and every victim's relationship to them. The other offenders keep their numbers.</summary>
    public void RemoveOffender(Guid offenderId, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var offender = FindOffender(offenderId);

        _offenders.Remove(offender);
        ForgetFilledAnswers(offender.Id);
        // As for an offense that goes: a victim's listed relationships stay listed, with what is left of them.
        OnVictimsByTheReport(FilledAnswerRules.VictimRelationships, victim => victim.RemoveRelationshipsTo(offender.SequenceNumber));

        RaiseNibrsChanged(IncidentNibrsSegments.Offender, offender.Id, IncidentNibrsChanges.Removed, $"Offender {offender.SequenceLabel}", context);
    }

    // -------------------------------------------------------
    // Name index upkeep
    // -------------------------------------------------------

    /// <summary>
    /// Moves the victims and offenders linked to <paramref name="fromNameId"/> to
    /// <paramref name="toNameId"/>, for a name merge or its undo. This is index upkeep, not an edit
    /// of the report: the segments keep their descriptors as reported, no lock is needed, and a
    /// voided, archived or deleted incident moves too, as arrests and citations do. It must not
    /// change an incident another user has open, since their save would put the old link back.
    /// <para>
    /// A segment whose move would list the same person twice (the incident already has the target
    /// as a victim, or as an offender) is left where it is and counted in
    /// <see cref="IncidentNibrsNameLinkMove.Left"/>. <paramref name="onlySegmentIds"/> limits the
    /// move to those segments, as an unmerge moves back only what its merge moved.
    /// </para>
    /// </summary>
    public IncidentNibrsNameLinkMove MoveNibrsNameLinks(
        Guid fromNameId,
        Guid toNameId,
        Guid? mergeId,
        Guid userId,
        TimeSpan lockTimeout,
        IReadOnlyCollection<Guid>? onlySegmentIds = null)
    {
        if (toNameId == Guid.Empty || toNameId == fromNameId)
            throw new DomainException("name.link.target", "Choose a different name to move the link to.");

        bool Selected(Guid id, Guid? nameId) =>
            nameId == fromNameId && (onlySegmentIds is null || onlySegmentIds.Contains(id));

        var victims = _victims.Where(v => Selected(v.Id, v.NameId)).ToList();
        var offenders = _offenders.Where(o => Selected(o.Id, o.NameId)).ToList();

        // One victim and one offender per person (see CheckVictimReferences and
        // EnsureNameNotAlreadyOffender), so at most one of each moves.
        var victimToMove = _victims.Any(v => v.NameId == toNameId) ? null : victims.FirstOrDefault();
        var offenderToMove = _offenders.Any(o => o.NameId == toNameId) ? null : offenders.FirstOrDefault();
        var left = victims.Count + offenders.Count - (victimToMove is null ? 0 : 1) - (offenderToMove is null ? 0 : 1);

        if (victimToMove is null && offenderToMove is null)
            return new IncidentNibrsNameLinkMove(null, null, left);

        EnsureNotLockedByAnother(userId, lockTimeout, $"Incident {IncidentNum}");

        if (victimToMove is not null)
        {
            victimToMove.MoveNameLink(toNameId);
            AddDomainEvent(new NameLinkMovedDomainEvent(
                NameLinkRecordTypes.IncidentVictim, victimToMove.Id, fromNameId, toNameId, mergeId, null, userId));
        }

        if (offenderToMove is not null)
        {
            offenderToMove.MoveNameLink(toNameId);
            AddDomainEvent(new NameLinkMovedDomainEvent(
                NameLinkRecordTypes.IncidentOffender, offenderToMove.Id, fromNameId, toNameId, mergeId, null, userId));
        }

        return new IncidentNibrsNameLinkMove(victimToMove?.Id, offenderToMove?.Id, left);
    }

    /// <summary>
    /// Moves one victim's link from <paramref name="fromNameId"/> to <paramref name="toNameId"/>,
    /// when a reviewer finds the wrong person was chosen. Unlike a merge, the people differ, so
    /// age, sex, race and ethnicity that are blank or equal to the previous person's
    /// (<paramref name="fromName"/>) take the new person's values (<paramref name="toName"/>) where
    /// the new person has one; values an officer entered themselves are kept.
    /// <para>
    /// Refused when the incident is voided, when it already has the target as a victim, and while
    /// another user holds its lock. A move that leaves the reported values as they are is index
    /// upkeep and needs no lock. A move that changes them is an edit of the report, so it needs
    /// what any NIBRS edit needs: an incident that isn't archived and, unless it is a draft, the
    /// reviewer's own lock. A draft is edited without a lock, so an officer's victim form opened
    /// before the move is refused on save instead (see the save commands' opened name).
    /// </para>
    /// <para>
    /// <paramref name="fromName"/> is the previous person's record as it is now, not as it was
    /// when the victim was prefilled. A value corrected on that record since then no longer
    /// matches and is kept as if the officer had entered it.
    /// </para>
    /// </summary>
    public void MoveVictimNameLink(
        Guid victimId, Guid fromNameId, Guid toNameId,
        NibrsNameDescriptors? fromName, NibrsNameDescriptors toName,
        string? reason, IModificationContext context, TimeSpan lockTimeout)
    {
        var victim = FindVictim(victimId);
        NameLinkRules.EnsureMove(victim.NameId, fromNameId, toNameId, "victim");
        EnsureNotVoidedForRelink();
        if (_victims.Any(v => v.NameId == toNameId))
            throw new DomainException("name.link.duplicate", NibrsCodes.OrganizationVictimTypes.Contains(victim.VictimType)
                ? "That organization is already a victim on this incident."
                : "That person is already a victim on this incident.");
        EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Incident {IncidentNum}");

        var before = victim.Details;
        var after = before with
        {
            NameId = toNameId,
            Age = NibrsNameDescriptors.Refill(before.Age, fromName?.Age, toName.Age),
            Sex = NibrsNameDescriptors.Refill(before.Sex, fromName?.Sex, toName.Sex),
            Race = NibrsNameDescriptors.Refill(before.Race, fromName?.Race, toName.Race),
            Ethnicity = NibrsNameDescriptors.Refill(before.Ethnicity, fromName?.Ethnicity, toName.Ethnicity),
        };
        var changesReport = DescriptorsDiffer(before.Age, before.Sex, before.Race, before.Ethnicity, after.Age, after.Sex, after.Race, after.Ethnicity);
        if (changesReport)
            EnsureCanEditForRelink(context, $"victim {victim.SequenceLabel}");
        victim.Apply(after);

        AddDomainEvent(new NameLinkMovedDomainEvent(
            NameLinkRecordTypes.IncidentVictim, victim.Id, fromNameId, toNameId, null, reason, context.UserId));
        if (changesReport)
        {
            AddDomainEvent(new IncidentNibrsSegmentChangedDomainEvent(
                Id, IncidentNibrsSegments.Victim, victim.Id, IncidentNibrsChanges.Updated, $"Victim {victim.SequenceLabel}", context.UserId));
        }
    }

    /// <summary>
    /// Moves one offender's link to another name, as <see cref="MoveVictimNameLink"/> does for a
    /// victim. Refused when the incident already has the target as an offender.
    /// </summary>
    public void MoveOffenderNameLink(
        Guid offenderId, Guid fromNameId, Guid toNameId,
        NibrsNameDescriptors? fromName, NibrsNameDescriptors toName,
        string? reason, IModificationContext context, TimeSpan lockTimeout)
    {
        var offender = FindOffender(offenderId);
        NameLinkRules.EnsureMove(offender.NameId, fromNameId, toNameId, "offender");
        EnsureNotVoidedForRelink();
        if (_offenders.Any(o => o.NameId == toNameId))
            throw new DomainException("name.link.duplicate", "That person is already an offender on this incident.");
        EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Incident {IncidentNum}");

        var before = offender.Details;
        var after = before with
        {
            NameId = toNameId,
            Age = NibrsNameDescriptors.Refill(before.Age, fromName?.Age, toName.Age),
            Sex = NibrsNameDescriptors.Refill(before.Sex, fromName?.Sex, toName.Sex),
            Race = NibrsNameDescriptors.Refill(before.Race, fromName?.Race, toName.Race),
            Ethnicity = NibrsNameDescriptors.Refill(before.Ethnicity, fromName?.Ethnicity, toName.Ethnicity),
        };
        var changesReport = DescriptorsDiffer(before.Age, before.Sex, before.Race, before.Ethnicity, after.Age, after.Sex, after.Race, after.Ethnicity);
        if (changesReport)
            EnsureCanEditForRelink(context, $"offender {offender.SequenceLabel}");
        offender.Apply(after);

        AddDomainEvent(new NameLinkMovedDomainEvent(
            NameLinkRecordTypes.IncidentOffender, offender.Id, fromNameId, toNameId, null, reason, context.UserId));
        if (changesReport)
        {
            AddDomainEvent(new IncidentNibrsSegmentChangedDomainEvent(
                Id, IncidentNibrsSegments.Offender, offender.Id, IncidentNibrsChanges.Updated, $"Offender {offender.SequenceLabel}", context.UserId));
        }
    }

    private static bool DescriptorsDiffer(string? age, string? sex, string? race, string? ethnicity,
        string? newAge, string? newSex, string? newRace, string? newEthnicity)
    {
        static string? Norm(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim().ToUpperInvariant();
        return (Norm(age), Norm(sex), Norm(race), Norm(ethnicity)) != (Norm(newAge), Norm(newSex), Norm(newRace), Norm(newEthnicity));
    }

    /// <summary>
    /// A relink that changes the reported descriptors is an edit of the report: the same rules as
    /// any NIBRS edit apply (not archived or deleted, allowed by the closed-record policy, and the
    /// reviewer's own lock unless the incident is a draft).
    /// </summary>
    private void EnsureCanEditForRelink(IModificationContext context, string segmentLabel)
    {
        if (Status == RecordStatus.Archived)
        {
            throw new DomainException("record.archived",
                $"Incident {IncidentNum} is archived, so the {segmentLabel}'s reported age, sex, race and ethnicity can't change. Moving them to this person would change them.");
        }

        if (Status != RecordStatus.Draft && LockedByUserId != context.UserId)
        {
            throw new DomainException("name.link.edit-required",
                $"Moving the {segmentLabel} to this person changes its reported age, sex, race or ethnicity. Open incident {IncidentNum} for editing, then move it again.");
        }

        EnsureCanEditNibrs(context);
    }

    /// <summary>
    /// A voided incident is not changed by hand, as its report involvements are not
    /// (InvolvementRules). A merge still moves its links, since that is index upkeep for the same
    /// person rather than a correction of the report.
    /// </summary>
    private void EnsureNotVoidedForRelink()
    {
        if (Status == RecordStatus.Voided)
            throw new DomainException("record.voided", "The incident has been voided and can no longer be changed.");
    }

    /// <summary>
    /// Refuses a victim's or an offender's save made from a form read at an older version of the incident (roadmap 1.27
    /// follow-up): the segments' edit rules first (a deleted incident, the lock), as for any change to them, then
    /// <paramref name="expected"/>, the version the segment was read with; null (a caller that sends none) is not checked.
    /// The segments' own saves do not move the version, so a screen that saves one mid-edit does not collide with itself;
    /// withdrawing a victim's pseudonym does, so a form loaded while it was in force is refused.
    /// </summary>
    public void EnsureSegmentVersion(Guid? expected, IModificationContext context)
    {
        if (expected is null)
            return;
        EnsureCanEditNibrs(context);
        EnsureVersion(expected, "incident");
    }

    // -------------------------------------------------------
    // Helpers
    // -------------------------------------------------------

    private void EnsureCanEditNibrs(IModificationContext context)
    {
        if (IsDeleted)
            throw new DomainException("record.deleted", "Deleted incidents can't be changed.");

        EnsureCanModify(context);

        if (Status != RecordStatus.Draft)
            EnsureUserOwnsLock(context.UserId);
    }

    /// <summary>
    /// A current Group A code an agency like this one reports: Group B offenses are reported only
    /// on arrests (error 264), and federal-only codes are rejected for local agencies (error 250).
    /// </summary>
    private static string CheckOffenseCode(string offenseCode)
    {
        var offense = NibrsOffenses.Find(offenseCode)
            ?? throw new DomainException("nibrs.offense.unknown-code",
                $"\"{offenseCode}\" is not a current NIBRS offense code.");

        if (offense.Group != NibrsOffenseGroup.GroupA)
        {
            throw new DomainException("nibrs.offense.group-b",
                $"{offense.Code} {offense.Name} is a Group B offense. Group B offenses are reported only when someone is arrested, on the arrest (error 264).");
        }

        if (offense.FederalOnly)
        {
            throw new DomainException("nibrs.offense.federal-only",
                $"{offense.Code} {offense.Name} is reported by federal and tribal agencies only (error 250).");
        }

        return offense.Code;
    }

    private void EnsureOffenseCodeNotUsed(string code, Guid? exceptOffenseId)
    {
        if (_offenses.Any(o => o.OffenseCode == code && o.Id != exceptOffenseId))
        {
            throw new DomainException("nibrs.offense.duplicate",
                $"This incident already reports offense {code}. Each offense code is reported once per incident (error 262).");
        }
    }

    private void CheckVictimReferences(IncidentVictimDetails details, Guid? exceptVictimId)
    {
        foreach (var code in details.OffenseCodes ?? [])
        {
            if (!_offenses.Any(o => o.OffenseCode == code.Trim().ToUpperInvariant()))
            {
                throw new DomainException("nibrs.victim.offense-missing",
                    $"The victim is connected to offense {code}, which is not on this incident (error 466).");
            }
        }

        foreach (var relationship in details.Relationships ?? [])
        {
            var offender = _offenders.FirstOrDefault(o => o.SequenceNumber == relationship.OffenderSequenceNumber);
            if (offender is null)
            {
                throw new DomainException("nibrs.victim.offender-missing",
                    $"Offender {relationship.OffenderSequenceNumber:00} is not on this incident (error 070).");
            }

            if (offender.IsUnknown)
            {
                throw new DomainException("nibrs.victim.relationship-unknown-offender",
                    "A relationship can't be entered for the unknown offender (00) (error 468).");
            }
        }

        if (details.NameId is { } nameId && _victims.Any(v => v.NameId == nameId && v.Id != exceptVictimId))
        {
            // An organization victim (roadmap 1.13, D17) is said as one.
            throw new DomainException("nibrs.victim.duplicate-name",
                $"This {(NibrsCodes.OrganizationVictimTypes.Contains(details.VictimType) ? "organization" : "person")} is already a victim "
                + "on this incident. Connect that victim to more offenses instead.");
        }
    }

    private void EnsureNameNotAlreadyOffender(Guid? nameId, Guid? exceptOffenderId)
    {
        if (nameId is { } id && _offenders.Any(o => o.NameId == id && o.Id != exceptOffenderId))
        {
            throw new DomainException("nibrs.offender.duplicate-name",
                "This person is already an offender on this incident.");
        }
    }

    private static int FirstFreeSequence(IEnumerable<int> used, int min, int max)
    {
        var taken = used.ToHashSet();
        for (var i = min; i <= max; i++)
        {
            if (!taken.Contains(i))
                return i;
        }

        throw new DomainException("nibrs.sequence.exhausted", "No sequence number is free.");
    }

    /// <summary>The refusal of an offense id that is not on this incident (a 404 over HTTP).</summary>
    public const string OffenseNotFoundCode = "nibrs.offense.not-found";

    /// <summary>The refusal of a victim id that is not on this incident (a 404 over HTTP).</summary>
    public const string VictimNotFoundCode = "nibrs.victim.not-found";

    /// <summary>The refusal of an offender id that is not on this incident (a 404 over HTTP).</summary>
    public const string OffenderNotFoundCode = "nibrs.offender.not-found";

    private IncidentOffense FindOffense(Guid offenseId) =>
        _offenses.FirstOrDefault(o => o.Id == offenseId)
        ?? throw new DomainException(OffenseNotFoundCode, "That offense is not on this incident.");

    private IncidentVictim FindVictim(Guid victimId) =>
        _victims.FirstOrDefault(v => v.Id == victimId)
        ?? throw new DomainException(VictimNotFoundCode, "That victim is not on this incident.");

    private IncidentOffender FindOffender(Guid offenderId) =>
        _offenders.FirstOrDefault(o => o.Id == offenderId)
        ?? throw new DomainException(OffenderNotFoundCode, "That offender is not on this incident.");

    private void RaiseNibrsChanged(string segment, Guid itemId, string change, string label, IModificationContext context) =>
        AddDomainEvent(new IncidentNibrsSegmentChangedDomainEvent(Id, segment, itemId, change, label, context.UserId));
}

/// <summary>
/// What <see cref="Incident.MoveNibrsNameLinks"/> moved: the victim and offender now on the target
/// name, if any, and how many segments stayed because the incident already lists the target.
/// </summary>
public sealed record IncidentNibrsNameLinkMove(Guid? VictimId, Guid? OffenderId, int Left);
