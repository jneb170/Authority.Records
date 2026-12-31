using System.Globalization;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>What a change of a draft's type did to the offenses it was asked about (roadmap 4.13, entry by type, E10).</summary>
/// <param name="RemovedOffenseIds">The offenses taken off: each was put on by the type and nobody had changed it since.</param>
/// <param name="KeptOffenseIds">The offenses asked for that stay: the officer added or changed each.</param>
/// <param name="AddedOffenses">The offenses the new type put on.</param>
/// <param name="AlreadyReportedCodes">The codes the new type would have put on that the report already has, which stay as they are.</param>
/// <param name="AnswersLeftBehind">What the officer had answered on an offense that went and no offense took over, an entry for each such offense.</param>
public sealed record IncidentEntryTypeChange(
    IReadOnlyList<Guid> RemovedOffenseIds,
    IReadOnlyList<Guid> KeptOffenseIds,
    IReadOnlyList<IncidentOffense> AddedOffenses,
    IReadOnlyList<string> AlreadyReportedCodes,
    IReadOnlyList<IncidentAnswersLeftBehind> AnswersLeftBehind);

/// <summary>
/// The officer's own answers that went with an offense a change of type took off (roadmap 4.13, entry by type, E10): nothing the
/// officer answered goes without being named.
/// </summary>
/// <param name="OffenseId">The offense that went.</param>
/// <param name="OffenseCode">Its code.</param>
/// <param name="Elements">The NIBRS data elements answered on it and not carried to another offense: numbers, never the answers.</param>
public sealed record IncidentAnswersLeftBehind(Guid OffenseId, string OffenseCode, IReadOnlyList<string> Elements);

/// <summary>
/// The type a report began from, and the answers the entry page filled in (roadmap 4.13, entry by type, E5, E13, E14 and E22).
/// The type is an aid to entry and nothing else: the entry page and a draft's screen read it, and nothing that prints, releases,
/// exports, searches, counts, submits or checks a report does (<c>EntryTypeAccessTests</c>). What a report is stays what its
/// offenses and charges say.
/// </summary>
public sealed partial class Incident
{
    /// <summary>The refusal of a type change, or of a note of a filled-in answer, on a report past Draft.</summary>
    public const string EntryTypeNotDraftCode = "incident.entry-type.not-draft";

    /// <summary>The refusal of a type that is switched off.</summary>
    public const string EntryTypeOffCode = "incident.entry-type.off";

    /// <summary>The refusal of an offense code the type's pattern does not file.</summary>
    public const string EntryTypeOffenseCode = "incident.entry-type.offense";

    private readonly List<IncidentFilledAnswer> _filledAnswers = new();

    /// <summary>The type the report began from, or was last changed to while a draft; null for one started blank.</summary>
    public Guid? EntryTypeId { get; private set; }

    /// <summary>The name of that type's pattern (<see cref="EntryPatterns"/>), kept in case the type is changed later.</summary>
    public string? EntryPattern { get; private set; }

    /// <summary>
    /// The key the entry page made for the one request that saves a whole new report (E22), unique in the agency, so a request
    /// sent twice saves once. Written by that request alone (4.13 PR 9a); null for a report made any other way.
    /// </summary>
    public Guid? StartKey { get; private set; }

    /// <summary>
    /// A digest of the request the report was saved from (E22), compared when its key comes again. Written with <see cref="StartKey"/>.
    /// It covers everything the report said then, so a court order that takes something out of the report empties it (roadmap 1.20):
    /// a report with a key and no digest was saved, and no request that comes with the key is the one it was saved from.
    /// </summary>
    public string? StartDigest { get; private set; }

    /// <summary>
    /// Keeps the key and digest of the one request that saves this new report (E22). Once, on a report that is being made:
    /// a report that has them keeps them.
    /// </summary>
    public void StartedBy(Guid startKey, string startDigest)
    {
        if (startKey == Guid.Empty)
            throw new ArgumentException("A start key is not empty.", nameof(startKey));
        if (string.IsNullOrWhiteSpace(startDigest) || startDigest.Length > MaxStartDigestLength)
            throw new ArgumentException($"A start digest has 1 to {MaxStartDigestLength} characters.", nameof(startDigest));
        if (StartKey is not null)
            throw new InvalidOperationException("This report already has its start key.");
        StartKey = startKey;
        StartDigest = startDigest;
    }

    /// <summary>The longest digest the report keeps (its column's length).</summary>
    public const int MaxStartDigestLength = 64;

    /// <summary>
    /// When the answers filled in for the state report were checked (E14): by the submit for review, or by the open where the
    /// agency does not review incident reports. Null while a report has filled-in answers nobody has checked, and for one that
    /// never had any. Written by the submit and the open alone (<c>NoteStateAnswersChecked</c>), and emptied when an answer is
    /// listed or follows an entry, or a change to a draft moves a listed one.
    /// </summary>
    public DateTime? StateAnswersCheckedOnUtc { get; private set; }

    /// <summary>Who checked them: the person who submitted or opened the report.</summary>
    public Guid? StateAnswersCheckedByUserId { get; private set; }

    /// <summary>The answers the entry page filled in that are still listed, oldest first (E13).</summary>
    public IReadOnlyList<IncidentFilledAnswer> FilledAnswers =>
        _filledAnswers.OrderBy(a => a.FilledOnUtc).ThenBy(a => a.Answer, StringComparer.Ordinal).ThenBy(a => a.EntryId).ToList();

    /// <summary>Keeps the type a new report begins from. Called by the factory alone, before the report is saved.</summary>
    internal void BeginFrom(ReportEntryType type)
    {
        EnsureTypeOfferedHere(type);
        EntryTypeId = type.Id;
        EntryPattern = type.Pattern;
    }

    /// <summary>The listed answer of that name on that entry, or null.</summary>
    public IncidentFilledAnswer? FindFilledAnswer(string answer, Guid entryId) =>
        _filledAnswers.FirstOrDefault(a => a.EntryId == entryId && string.Equals(a.Answer, answer, StringComparison.Ordinal));

    /// <summary>
    /// Whether the type put that offense on the report and nobody has changed it since (E13): it is listed, and still has the
    /// code that was filled in.
    /// </summary>
    public bool IsUntouchedOffenseOfType(Guid offenseId) =>
        _offenses.FirstOrDefault(o => o.Id == offenseId) is { } offense
        && FindFilledAnswer(IncidentFilledAnswer.Offense, offenseId) is { } filled
        && string.Equals(filled.Value, offense.OffenseCode, StringComparison.Ordinal);

    /// <summary>
    /// Whether the type put that charge on the report and it is still the same link (E13). A charge the officer took off and put
    /// back is a new link, and theirs.
    /// </summary>
    public bool IsUntouchedChargeOfType(Guid chargeLinkId, Guid chargeId) =>
        FindFilledAnswer(IncidentFilledAnswer.Charge, chargeLinkId) is { } filled
        && string.Equals(filled.Value, chargeId.ToString("N"), StringComparison.Ordinal);

    /// <summary>
    /// Lists an answer the entry page filled in on a draft (E13), in place of an earlier one for the same answer on the same entry.
    /// It records that the answer was filled in and changes no answer. Past Draft the list is kept for the reviewer and not added to.
    /// </summary>
    public IncidentFilledAnswer NoteFilledAnswer(string answer, Guid entryId, string value, FilledAnswerKind kind, IModificationContext context)
    {
        EnsureDraftForEntry(context, "Answers are filled in only while a report is a draft.");
        var name = IncidentFilledAnswer.CheckAnswer(answer);
        _filledAnswers.RemoveAll(a => a.EntryId == entryId && string.Equals(a.Answer, name, StringComparison.Ordinal));
        if (_filledAnswers.Count >= IncidentFilledAnswer.MaxPerIncident)
            throw new DomainException("incident.filled-answer.too-many", $"A report lists at most {IncidentFilledAnswer.MaxPerIncident} filled-in answers.");
        var filled = new IncidentFilledAnswer(Id, name, entryId, value, kind, Clock.UtcNow);
        _filledAnswers.Add(filled);
        // A report with filled-in answers nobody has looked at since is not a checked one (E14).
        ForgetStateAnswersChecked();
        return filled;
    }

    /// <summary>
    /// Takes an answer off the list: the officer chose or changed it, so it is theirs (E13), or the entry it was on has left the
    /// report. Nothing of the answer itself changes.
    /// </summary>
    public void ForgetFilledAnswers(Guid entryId, string? answer = null) =>
        _filledAnswers.RemoveAll(a => a.EntryId == entryId && (answer is null || string.Equals(a.Answer, answer, StringComparison.Ordinal)));

    /// <summary>
    /// Changes the type of a draft (E10). Of <paramref name="removeOffenseIds"/>, an offense goes only if the old type put it on
    /// and nobody has changed it since; any other stays, and the answer says which. Then the new type's offenses are put on,
    /// each listed as filled in from the type, except a code the report already has. The officer's own offenses are never removed.
    /// The charges, which are saved in a table of their own, are the caller's to change by the same rule
    /// (<see cref="IsUntouchedChargeOfType"/>).
    /// <para>
    /// What the officer answered on an offense that goes is carried to the offense that replaces it, where that offense asks
    /// the same question: to the same code where the new type puts it on again, and otherwise the first removed to the first put
    /// on, the second to the second. Carried, it is still the officer's own and is not listed. The victims connected to it are connected to the one that replaces it, as when an offense is
    /// reclassified, but not where it can have no victim of their type: society for a person, or the other way round. An answer the entry page filled in on the removed offense goes with it. One of the officer's that no
    /// offense takes over goes too, and the answer names it (<see cref="IncidentEntryTypeChange.AnswersLeftBehind"/>).
    /// </para>
    /// </summary>
    /// <param name="addOffenseCodes">
    /// The codes the new type puts on: each one of its pattern's, and the code of the kind chosen ahead where the type has one.
    /// </param>
    /// <param name="expectedVersion">The version of the report the change was made from; another is refused, after the lock.</param>
    public IncidentEntryTypeChange ChangeEntryType(
        ReportEntryType type, IReadOnlyCollection<Guid> removeOffenseIds, IReadOnlyCollection<string> addOffenseCodes,
        Guid expectedVersion, IModificationContext context)
    {
        EnsureDraftForEntry(context, "Only a draft's type can be changed.");
        // The dialog listed what goes from the report as it was read: one whose version moved since is read again first. A saved state
        // answer does not move the version and loses nothing here: the officer's answers are read below, as they are now.
        EnsureVersion(expectedVersion, "incident");
        EnsureTypeOfferedHere(type);

        var pattern = EntryPatterns.Get(type.Pattern);
        var allowed = pattern.FindKind(type.Kind) is { } kind ? [kind.OffenseCode] : pattern.OffenseCodes;
        var codes = addOffenseCodes.Select(c => c?.Trim().ToUpperInvariant() ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();
        if (codes.FirstOrDefault(c => !allowed.Contains(c, StringComparer.Ordinal)) is { } other)
            throw new DomainException(EntryTypeOffenseCode, allowed.Count == 0
                ? $"The type \"{type.Name}\" files no offense, so it puts none on the report."
                : $"The type \"{type.Name}\" does not file offense {other}. It files: {string.Join(", ", allowed)}.");

        var (previousTypeId, previousPattern) = (EntryTypeId, EntryPattern);
        // The victims whose connections the entry page filled in and nobody has changed: whatever the change makes of them, nobody
        // chose that either, so each is listed again at the end with the value it then has.
        var listedConnections = _victims
            .Select(v => (Victim: v, Listed: FindFilledAnswer(FilledAnswerRules.VictimOffenses, v.Id)))
            .Where(x => x.Listed is not null && IsSameAnswer(x.Listed.Value, StoredAnswer(FilledAnswerRules.VictimOffenses, x.Victim.Id)))
            .Select(x => (x.Victim, x.Listed!.Kind)).ToList();
        var kept = new List<Guid>();
        var leavers = new List<LeavingOffense>();
        foreach (var offenseId in removeOffenseIds.Distinct())
        {
            // One that is gone already is neither removed nor kept.
            if (_offenses.FirstOrDefault(o => o.Id == offenseId) is not { } leaving)
                continue;
            if (!IsUntouchedOffenseOfType(offenseId))
            {
                kept.Add(offenseId);
                continue;
            }
            // Read before the offense goes: its list rows and its victims' connections go with it.
            leavers.Add(new LeavingOffense(offenseId, leaving.OffenseCode, OfficersAnswersOn(leaving),
                [.. _victims.Where(v => v.OffenseCodeList.Contains(leaving.OffenseCode, StringComparer.Ordinal))]));
            RemoveOffense(offenseId, context);
        }

        EntryTypeId = type.Id;
        EntryPattern = type.Pattern;

        var already = codes.Where(c => _offenses.Any(o => o.OffenseCode == c)).ToList();
        var putOn = codes.Except(already, StringComparer.Ordinal).ToList();
        // An offense that comes back takes over from itself, and only the others pair in order: by order alone a type that puts
        // a code back on would hand it another offense's answers and lose its own.
        var inOrder = new Queue<LeavingOffense>(leavers.Where(l => !putOn.Contains(l.OffenseCode, StringComparer.Ordinal)));
        var takenOverBy = new Dictionary<Guid, string>();
        var added = new List<IncidentOffense>();
        foreach (var code in putOn)
        {
            var replaced = leavers.Find(l => l.OffenseCode == code) ?? (inOrder.TryDequeue(out var next) ? next : null);
            if (replaced is not null)
                takenOverBy[replaced.OffenseId] = code;
            var carried = replaced?.Answers.AskedBy(code) ?? OfficersOffenseAnswers.None;
            var offense = AddOffense(code, carried.Details, context);
            if (carried.PropertyLoss is not null)
                offense.SetPropertyLoss(carried.PropertyLoss, carried.DrugTypesNotSeized);
            foreach (var victim in replaced?.VictimsOf(code) ?? [])
                victim.ConnectOffenseCode(code);
            NoteFilledAnswer(IncidentFilledAnswer.Offense, offense.Id, code, FilledAnswerKind.FromType, context);
            added.Add(offense);
        }

        foreach (var (victim, filledAs) in listedConnections)
        {
            _filledAnswers.RemoveAll(a => a.EntryId == victim.Id && a.Answer == FilledAnswerRules.VictimOffenses);
            if (StoredAnswer(FilledAnswerRules.VictimOffenses, victim.Id) is { } connected)
                _filledAnswers.Add(new IncidentFilledAnswer(Id, FilledAnswerRules.VictimOffenses, victim.Id, connected, filledAs, Clock.UtcNow));
        }

        var leftBehind = new List<IncidentAnswersLeftBehind>();
        foreach (var leaver in leavers)
        {
            var isTakenOver = takenOverBy.TryGetValue(leaver.OffenseId, out var by);
            var carried = isTakenOver ? leaver.Answers.AskedBy(by!) : OfficersOffenseAnswers.None;
            var left = leaver.Answers.Elements().Except(carried.Elements(), StringComparer.Ordinal).ToList();
            if (leaver.Victims.Count > (isTakenOver ? leaver.VictimsOf(by!).Count : 0))
                left.Add(VictimConnectionElement);
            if (left.Count > 0)
                leftBehind.Add(new IncidentAnswersLeftBehind(leaver.OffenseId, leaver.OffenseCode, left));
        }

        // The offenses' and charges' own events say what was put on and taken off, as for a change by hand. This one says that the
        // type did it: without it the trail would show the officer adding them.
        AddDomainEvent(new IncidentEntryTypeChangedDomainEvent(
            Id, type.Id, type.Pattern, previousTypeId, previousPattern,
            [.. added.Select(o => o.OffenseCode)], [.. leavers.Select(l => l.OffenseCode)], context.UserId));

        // Another screen that has the draft open read the old type: its next save is refused, as after any change to the report.
        MarkContentChanged();
        return new IncidentEntryTypeChange([.. leavers.Select(l => l.OffenseId)], kept, added, already, leftBehind);
    }

    /// <summary>DE 24, the offenses a victim is connected to: on the victim, and lost with the offense it names.</summary>
    private const string VictimConnectionElement = "24";

    /// <summary>An offense a change of type takes off, as it was: the officer's answers on it and the victims connected to it.</summary>
    private sealed record LeavingOffense(Guid OffenseId, string OffenseCode, OfficersOffenseAnswers Answers, IReadOnlyList<IncidentVictim> Victims)
    {
        /// <summary>
        /// Those of its victims the offense in its place can have: society alone is the victim of a crime against society (error 465)
        /// and of no other (464, 467). One with no type yet goes along, and so does everyone where the same offense is put on again.
        /// </summary>
        public IReadOnlyList<IncidentVictim> VictimsOf(string code)
        {
            var againstSociety = NibrsOffenses.Find(code)?.CrimeAgainst == "Society";
            return code == OffenseCode
                ? Victims
                : [.. Victims.Where(v => string.IsNullOrEmpty(v.VictimType) || (v.VictimType == NibrsCodes.VictimSociety) == againstSociety)];
        }
    }

    /// <summary>
    /// What the officer answered on an offense (E10, E13): each answer of its segment that is set and is not listed as filled
    /// in. A listed one is not the officer's, whatever value the list has for it, and is never carried as if it were.
    /// </summary>
    private OfficersOffenseAnswers OfficersAnswersOn(IncidentOffense offense)
    {
        bool Own(string element, string? stored) => !string.IsNullOrEmpty(stored) && FindFilledAnswer(element, offense.Id) is null;

        return new OfficersOffenseAnswers(
            new IncidentOffenseDetails
            {
                AttemptedCompleted = Own("7", offense.AttemptedCompleted) ? offense.AttemptedCompleted : null,
                OffenderSuspectedOfUsing = Own("8", offense.OffenderSuspectedOfUsing) ? offense.OffenderSuspectedOfUsingCodes : [],
                BiasMotivations = Own("8A", offense.BiasMotivations) ? offense.BiasMotivationCodes : [],
                LocationType = Own("9", offense.LocationType) ? offense.LocationType : null,
                PremisesEntered = Own("10", offense.PremisesEntered?.ToString(CultureInfo.InvariantCulture)) ? offense.PremisesEntered : null,
                MethodOfEntry = Own("11", offense.MethodOfEntry) ? offense.MethodOfEntry : null,
                CriminalActivities = Own("12", offense.CriminalActivities) ? offense.CriminalActivityCodes : [],
                Weapons = Own("13", offense.Weapons) ? offense.WeaponList : [],
            },
            Own("14", offense.PropertyLoss) ? offense.PropertyLoss : null,
            Own("20", offense.DrugTypesNotSeized) ? offense.DrugTypesNotSeizedCodes : []);
    }

    /// <summary>
    /// The officer's answers on one offense: its segment's fields, its property answer of None or Unknown, and the drug types
    /// that were not seized where it is a 35A answered None.
    /// </summary>
    private sealed record OfficersOffenseAnswers(IncidentOffenseDetails Details, string? PropertyLoss, IReadOnlyList<string> DrugTypesNotSeized)
    {
        public static OfficersOffenseAnswers None { get; } = new(new IncidentOffenseDetails(), null, []);

        /// <summary>The NIBRS data elements that hold an answer, in the order of the offense's form.</summary>
        public IEnumerable<string> Elements()
        {
            if (Details.AttemptedCompleted is not null) yield return "7";
            if (Details.OffenderSuspectedOfUsing.Count > 0) yield return "8";
            if (Details.BiasMotivations.Count > 0) yield return "8A";
            if (Details.LocationType is not null) yield return "9";
            if (Details.PremisesEntered is not null) yield return "10";
            if (Details.MethodOfEntry is not null) yield return "11";
            if (Details.CriminalActivities.Count > 0) yield return "12";
            if (Details.Weapons.Count > 0) yield return "13";
            if (PropertyLoss is not null) yield return "14";
            if (DrugTypesNotSeized.Count > 0) yield return "20";
        }

        /// <summary>
        /// The answers an offense of that code asks for too, by the rules the entry screens follow
        /// (<see cref="NibrsOffenseFields"/>). One it does not ask, or cannot take, is left behind: the new offense starts
        /// without it, and the report's check says what it still needs.
        /// </summary>
        public OfficersOffenseAnswers AskedBy(string code)
        {
            var location = Details.LocationType == NibrsCodes.CyberspaceLocationType && !NibrsOffenseFields.AllowsCyberspace(code)
                ? null
                : Details.LocationType;
            var onlyBias = NibrsOffenseFields.OnlyBiasMotivations(code);
            var activities = NibrsOffenseFields.CriminalActivities(code).Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
            var notWeapons = NibrsOffenseFields.WeaponsNotAllowed(code);
            var loss = NibrsOffenseFields.UsesProperty(code) ? PropertyLoss : null;

            return new OfficersOffenseAnswers(
                new IncidentOffenseDetails
                {
                    AttemptedCompleted = NibrsOffenseFields.MustBeCompleted(code) && Details.AttemptedCompleted != "C" ? null : Details.AttemptedCompleted,
                    OffenderSuspectedOfUsing = Details.OffenderSuspectedOfUsing,
                    BiasMotivations = onlyBias.Count > 0 && !Details.BiasMotivations.All(onlyBias.Contains) ? [] : Details.BiasMotivations,
                    LocationType = location,
                    PremisesEntered = NibrsOffenseFields.UsesPremisesEntered(code, location) ? Details.PremisesEntered : null,
                    MethodOfEntry = NibrsOffenseFields.UsesMethodOfEntry(code) ? Details.MethodOfEntry : null,
                    CriminalActivities = Details.CriminalActivities.All(activities.Contains) ? Details.CriminalActivities : [],
                    Weapons = NibrsOffenseFields.UsesWeapons(code) && !Details.Weapons.Any(w => notWeapons.Contains(w.Code)) ? Details.Weapons : [],
                },
                loss,
                // Taken only by a 35A answered None (error 365).
                code == NibrsPropertySegments.DrugViolations && loss == NibrsCodes.LossNone ? DrugTypesNotSeized : []);
        }
    }

    private void EnsureDraftForEntry(IModificationContext context, string refusal)
    {
        if (IsDeleted)
            throw new DomainException("record.deleted", "Deleted incidents can't be changed.");
        // Past Draft it can never be done, whoever holds the lock: said first, so nobody takes the lock to try.
        if (Status != RecordStatus.Draft)
            throw new DomainException(EntryTypeNotDraftCode, refusal);
        EnsureCanModify(context);
    }

    private void EnsureTypeOfferedHere(ReportEntryType type)
    {
        if (type.AgencyId != AgencyId || type.JurisdictionId != JurisdictionId)
            throw new DomainException("incident.entry-type.other-agency", "That type is not one of this report's agency.");
        if (!type.IsActive)
            throw EntryTypeOff(type);
    }

    /// <summary>The refusal of a type that is switched off: a report neither begins from one nor is changed to one.</summary>
    public static DomainException EntryTypeOff(ReportEntryType type) =>
        new(EntryTypeOffCode, $"The type \"{type.Name}\" is switched off. Choose another, or start with a blank report.");
}
