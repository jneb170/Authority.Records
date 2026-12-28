using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// What makes one narrative of an arrest its probable cause affidavit (post-MVP item 12, PR 2; "The affidavit" in
/// <c>Documents/specs/narrative-kinds.md</c>). The statement is the narrative, so its editor, lock, templates, pseudonym rules and
/// court order handling are those of any other; this row is fixed when the narrative is created and never turns it into or out of
/// another narrative. An arrest can have several, numbered in the order they were started, and one can name the one it replaces.
/// <para>
/// It holds the writer's choices (which of the arrest's charges it alleges, who the affiant is, which closing words), and, once the
/// signed paper is back, how and before whom it was sworn and which print was signed. From then on the text is locked: nothing here
/// changes but a correction of the marking itself, with a reason. The person, the charges' wording, the offense's date and place and
/// the arrest's are not copied here: each print reads them again, and the signed print's kept file
/// (<see cref="ArrestAffidavitFile"/>) is what holds them as they were sworn to.
/// </para>
/// </summary>
public sealed class ArrestAffidavit : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const string CodePrefix = "arrest.affidavit.";

    /// <summary>As long as a display name can be: an account with no name shows its email address.</summary>
    public const int MaxNameLength = 256;
    public const int MaxTitleLength = 100;
    public const int MaxCountyLength = 100;
    public const int MaxReasonLength = 500;

    /// <summary>How far ahead of the server's clock, or before the print it was sworn on, a sworn time may be typed: clocks differ by a little.</summary>
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ArrestId { get; private set; }

    /// <summary>The narrative that holds the statement, linked to the arrest.</summary>
    public Guid NarrativeId { get; private set; }

    /// <summary>Its number among the arrest's affidavits, from 1, in the order they were started. Never reused.</summary>
    public int Number { get; private set; }

    /// <summary>The sworn affidavit of the same arrest that this one corrects; both are kept.</summary>
    public Guid? ReplacesAffidavitId { get; private set; }

    /// <summary>The arrest's charge lines this affidavit alleges (<see cref="ArrestChargeLink"/> ids), as stored: see <see cref="ChargeLines"/>.</summary>
    public string ChargeLineIds { get; private set; } = string.Empty;

    /// <summary>
    /// The affiant where it is not the arresting officer the arrest names: another officer of the agency, who wrote it. Null for the
    /// arresting officer. Once sworn, the affiant of the signed print, where that print names a person of the agency.
    /// </summary>
    public Guid? AffiantUserId { get; private set; }

    /// <summary>
    /// One of <see cref="AffidavitForms"/> chosen for this document alone, where the agency's setting lets the writer choose; null to
    /// follow the setting.
    /// </summary>
    public string? Form { get; private set; }

    // ---- Once sworn ----

    /// <summary>One of <see cref="AffidavitSignings"/>; null while it is not marked as sworn.</summary>
    public string? SignedHow { get; private set; }

    /// <summary>When it was sworn to, or the declaration signed, as the paper says.</summary>
    public DateTime? SwornAtUtc { get; private set; }

    /// <summary>The form of the print that was signed.</summary>
    public string? SwornForm { get; private set; }

    /// <summary>Who gave the oath, where it was somebody of the agency chosen from its people; null for a name that was typed.</summary>
    public Guid? OathGiverUserId { get; private set; }

    public string? OathGiverName { get; private set; }
    public string? OathGiverTitle { get; private set; }

    /// <summary>The county a declaration was signed in.</summary>
    public string? DeclarationCounty { get; private set; }

    /// <summary>The print that was signed: its kept file is the affidavit from then on.</summary>
    public Guid? SignedFileId { get; private set; }

    /// <summary>The affiant as the signed print names them.</summary>
    public string? AffiantName { get; private set; }

    public string? AffiantBadge { get; private set; }

    public Guid? MarkedSwornByUserId { get; private set; }
    public DateTime? MarkedSwornAtUtc { get; private set; }

    /// <summary>
    /// What the marking first said, kept when it is first corrected and never changed after: the kept print's lines are blank, so nothing
    /// else says it. Null while the marking was never corrected.
    /// </summary>
    public DateTime? FirstSwornAtUtc { get; private set; }

    public string? FirstOathGiverName { get; private set; }
    public string? FirstOathGiverTitle { get; private set; }
    public string? FirstDeclarationCounty { get; private set; }

    /// <summary>Why the marking was last corrected (a wrong date typed); the paper and its file never change.</summary>
    public string? CorrectionReason { get; private set; }

    public Guid? CorrectedByUserId { get; private set; }
    public DateTime? CorrectedAtUtc { get; private set; }

    public bool IsSworn => SignedHow is not null;

    /// <summary>The charge lines it alleges, in the order they were ticked.</summary>
    public IReadOnlyList<Guid> ChargeLines => ChargeLineIds.Length == 0
        ? []
        : [.. ChargeLineIds.Split(',').Select(Guid.Parse)];

    private ArrestAffidavit() { } // EF

    public ArrestAffidavit(Guid jurisdictionId, Guid agencyId, Guid arrestId, Guid narrativeId, int number, ArrestAffidavit? replaces = null)
    {
        if (number < 1)
            throw new ArgumentOutOfRangeException(nameof(number));
        if (replaces is not null)
        {
            if (replaces.ArrestId != arrestId)
                throw new DomainException(CodePrefix + "replaces.other-arrest", "An affidavit replaces one of the same arrest.");
            if (!replaces.IsSworn)
                throw new DomainException(CodePrefix + "replaces.not-sworn",
                    "Only a sworn affidavit is replaced. One that is not sworn yet can be changed.");
        }

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        ArrestId = arrestId;
        NarrativeId = narrativeId;
        Number = number;
        ReplacesAffidavitId = replaces?.Id;
    }

    /// <summary>The writer's choices. The caller has checked that each charge line is the arrest's and that the affiant is of the agency.</summary>
    /// <returns>False when nothing changed.</returns>
    public bool SetChoices(IReadOnlyList<Guid> chargeLines, Guid? affiantUserId, string? form)
    {
        EnsureNotSworn();
        if (form is not null && !AffidavitForms.IsKnown(form))
            throw new DomainException(CodePrefix + "form", "Choose the oath or the declaration.");

        var lines = string.Join(',', chargeLines.Distinct());
        if (lines == ChargeLineIds && affiantUserId == AffiantUserId && form == Form)
            return false;
        ChargeLineIds = lines;
        AffiantUserId = affiantUserId;
        Form = form;
        return true;
    }

    /// <summary>
    /// Records that <paramref name="signed"/>, a print of this affidavit, came back signed. The caller has checked that neither the
    /// statement nor a filled part changed since that print. What is typed is checked as <see cref="CorrectMarking"/> checks it.
    /// </summary>
    public void MarkSworn(ArrestAffidavitFile signed, string signedHow, AffidavitMarking marking, Guid userId, DateTime nowUtc)
    {
        EnsureNotSworn();
        ArgumentNullException.ThrowIfNull(signed);
        if (signed.AffidavitId != Id)
            throw new DomainException(CodePrefix + "print.other", "That print is of another affidavit.");
        if (!AffidavitSignings.All.Contains(signedHow))
            throw new DomainException(CodePrefix + "signing", "Say how it was signed.");

        Apply(Checked(marking, signed.Form, signed.AffiantUserId, signed.AffiantName, signed.CreatedAtUtc, nowUtc));
        SignedHow = signedHow;
        SwornForm = signed.Form;
        SignedFileId = signed.Id;
        AffiantUserId = signed.AffiantUserId;
        AffiantName = signed.AffiantName;
        AffiantBadge = signed.AffiantBadge;
        MarkedSwornByUserId = userId;
        MarkedSwornAtUtc = nowUtc;
        AddDomainEvent(new ArrestAffidavitSwornDomainEvent(Id, ArrestId, JurisdictionId, AgencyId, Number, signed.Form, signedHow, userId));
    }

    /// <summary>
    /// Corrects a mistake in the marking (a wrong date typed, a misspelled name), with the reason. The signed paper, its kept file and
    /// the statement stay as they are, and "sworn" is never taken back. What it first said is kept beside it.
    /// </summary>
    /// <param name="printedAtUtc">When the signed print was made; null where its file is no longer kept.</param>
    public void CorrectMarking(AffidavitMarking marking, string reason, DateTime? printedAtUtc, Guid userId, DateTime nowUtc)
    {
        if (!IsSworn)
            throw new DomainException(CodePrefix + "not-sworn", "This affidavit is not marked as sworn, so there is no marking to correct.");
        var why = reason?.Trim() ?? "";
        if (why.Length == 0)
            throw new DomainException(CodePrefix + "correction.reason", "Say why the marking is corrected.");
        if (why.Length > MaxReasonLength)
            throw new DomainException(CodePrefix + "correction.reason.length", $"The reason must not exceed {MaxReasonLength} characters.");

        var corrected = Checked(marking, SwornForm!, AffiantUserId, AffiantName, printedAtUtc, nowUtc);
        string?[] parts =
        [
            corrected.SwornAtUtc != SwornAtUtc ? "the date and time" : null,
            corrected.OathGiverUserId != OathGiverUserId || corrected.OathGiverName != OathGiverName ? "who gave the oath" : null,
            corrected.OathGiverTitle != OathGiverTitle ? "their title" : null,
            corrected.DeclarationCounty != DeclarationCounty ? "the county" : null,
        ];
        var changed = parts.OfType<string>().ToList();
        if (changed.Count == 0)
            throw new DomainException(CodePrefix + "correction.nothing", "Nothing was changed.");
        if (FirstSwornAtUtc is null)
            (FirstSwornAtUtc, FirstOathGiverName, FirstOathGiverTitle, FirstDeclarationCounty) = (SwornAtUtc, OathGiverName, OathGiverTitle, DeclarationCounty);
        Apply(corrected);
        AddDomainEvent(new ArrestAffidavitMarkingCorrectedDomainEvent(Id, ArrestId, JurisdictionId, AgencyId, Number, changed, userId));
        CorrectionReason = why;
        CorrectedByUserId = userId;
        CorrectedAtUtc = nowUtc;
    }

    /// <summary>Refused once sworn: the caller's own change, or that of the statement (asked by the narrative guard).</summary>
    public void EnsureNotSworn()
    {
        if (IsSworn)
            throw new DomainException(CodePrefix + "sworn",
                "This affidavit is sworn, so it can't be changed or deleted. To correct it, write a new affidavit that replaces it.");
    }

    private void Apply(AffidavitMarking marking)
    {
        SwornAtUtc = marking.SwornAtUtc;
        OathGiverUserId = marking.OathGiverUserId;
        OathGiverName = marking.OathGiverName;
        OathGiverTitle = marking.OathGiverTitle;
        DeclarationCounty = marking.DeclarationCounty;
    }

    /// <summary>
    /// What a marking must say for the form that was signed. An oath: the name of who gave it, who is not the affiant (the same
    /// person of the agency where both were chosen from its people, else the same name). A declaration: the county, and nobody else.
    /// </summary>
    private static AffidavitMarking Checked(AffidavitMarking typed, string form, Guid? affiantUserId, string? affiantName, DateTime? printedAtUtc, DateTime nowUtc)
    {
        var swornAt = DateTime.SpecifyKind(typed.SwornAtUtc, DateTimeKind.Utc);
        if (swornAt > nowUtc + ClockTolerance)
            throw new DomainException(CodePrefix + "sworn-at.future", "The date and time it was sworn can't be in the future.");
        if (printedAtUtc is { } printed && swornAt < printed - ClockTolerance)
            throw new DomainException(CodePrefix + "sworn-at.before-print",
                "It can't have been sworn before the paper was printed. Check the date and time.");

        var name = Text(typed.OathGiverName);
        var title = Text(typed.OathGiverTitle);
        var county = Text(typed.DeclarationCounty);
        if (form == AffidavitForms.Declaration)
        {
            if (county is null)
                throw new DomainException(CodePrefix + "county", "Enter the county the declaration was signed in.");
            if (county.Length > MaxCountyLength)
                throw new DomainException(CodePrefix + "county.length", $"The county must not exceed {MaxCountyLength} characters.");
            if (name is not null || title is not null || typed.OathGiverUserId is not null)
                throw new DomainException(CodePrefix + "declaration.oath", "A declaration is signed by the affiant alone: nobody gives an oath.");
            return new AffidavitMarking(swornAt, null, null, null, county);
        }

        if (name is null)
            throw new DomainException(CodePrefix + "oath-giver", "Enter the name of the person who gave the oath.");
        if (name.Length > MaxNameLength)
            throw new DomainException(CodePrefix + "oath-giver.length", $"The name must not exceed {MaxNameLength} characters.");
        if (title is { Length: > MaxTitleLength })
            throw new DomainException(CodePrefix + "oath-title.length", $"The title must not exceed {MaxTitleLength} characters.");
        if (county is not null)
            throw new DomainException(CodePrefix + "oath.county", "A county is recorded for a declaration only.");
        // By who they are where both are the agency's people: two officers can have one name.
        var isAffiant = typed.OathGiverUserId is { } giver && affiantUserId is { } affiant ? giver == affiant : SameName(name, affiantName);
        if (isAffiant)
            throw new DomainException(CodePrefix + "oath-giver.affiant", "The affiant can't give their own oath. Enter the person it was sworn before.");
        return new AffidavitMarking(swornAt, typed.OathGiverUserId, name, title, null);
    }

    /// <summary>Two names of one person as typed: the same letters and digits, whatever the case, spacing and punctuation.</summary>
    internal static bool SameName(string? a, string? b)
    {
        static string Key(string? s) => string.Concat((s ?? "").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant));
        var key = Key(a);
        return key.Length > 0 && key == Key(b);
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>What a marking says of the signing: when, and for an oath before whom, for a declaration in which county.</summary>
public sealed record AffidavitMarking(
    DateTime SwornAtUtc, Guid? OathGiverUserId, string? OathGiverName, string? OathGiverTitle, string? DeclarationCounty);
