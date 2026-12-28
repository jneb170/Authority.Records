using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>Which of the three kinds a filled-in answer was (roadmap 4.13, entry by type, E12 and E16). Stored by name.</summary>
public enum FilledAnswerKind
{
    /// <summary>It follows from the type: the offense code where the pattern has one, and what its definition fixes.</summary>
    FromType,

    /// <summary>It follows from what was entered, by one of the specification's rules.</summary>
    FromEntries,

    /// <summary>One of the two usual answers (E16).</summary>
    Usual,
}

/// <summary>
/// One answer the entry page filled in for the officer to check (roadmap 4.13, entry by type, E13): which answer, the entry of
/// the report it is on, the value filled in, which kind of fill it was, and when. While the answer still holds
/// <see cref="Value"/> it is <i>untouched</i>; one the officer chose or changed is theirs and is no longer listed.
/// <para>
/// It holds codes and ids, and no text anyone typed (the constructor refuses anything else). Part of the <see cref="Incident"/>
/// aggregate, so it follows the report's agency, soft delete, sealing and court order holds.
/// </para>
/// </summary>
public sealed class IncidentFilledAnswer
{
    /// <summary>The answer name of an offense the type put on the report: <see cref="EntryId"/> is the offense, <see cref="Value"/> its code.</summary>
    public const string Offense = "offense";

    /// <summary>The answer name of a charge the type put on the report: <see cref="EntryId"/> is the charge's link to the report, <see cref="Value"/> the charge's id.</summary>
    public const string Charge = "charge";

    public const int AnswerMaxLength = 20;
    public const int ValueMaxLength = 100;

    /// <summary>The most one report lists: every fill of an entry page fits many times over.</summary>
    public const int MaxPerIncident = 200;

    public Guid Id { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>The NIBRS data element's number ("7", "8A", "25"), or <see cref="Offense"/> or <see cref="Charge"/> for a row the type put on.</summary>
    public string Answer { get; private set; } = string.Empty;

    /// <summary>The offense, victim, offender or property entry the answer is on; the report itself for an answer of the whole report.</summary>
    public Guid EntryId { get; private set; }

    /// <summary>The value filled in: a code, a number or an id, as the answer is stored.</summary>
    public string Value { get; private set; } = string.Empty;

    public FilledAnswerKind Kind { get; private set; }
    public DateTime FilledOnUtc { get; private set; }

    private IncidentFilledAnswer() { } // EF

    internal IncidentFilledAnswer(Guid incidentId, string answer, Guid entryId, string value, FilledAnswerKind kind, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        IncidentId = incidentId;
        Answer = CheckAnswer(answer);
        EntryId = entryId == Guid.Empty ? throw new DomainException("incident.filled-answer.entry", "Say which entry of the report the answer is on.") : entryId;
        Value = CheckValue(value);
        Kind = Enum.IsDefined(kind) ? kind : throw new DomainException("incident.filled-answer.kind", "That is not a kind of filled-in answer.");
        FilledOnUtc = nowUtc;
    }

    /// <summary>The report changed the answer and nobody chose the new value: the listed value goes with it, and the answer stays listed.</summary>
    internal void MoveTo(string value) => Value = CheckValue(value);

    /// <summary>A data element's number with at most one letter, or one of the two row names.</summary>
    internal static string CheckAnswer(string? answer)
    {
        var name = answer?.Trim() ?? string.Empty;
        var isElement = name.Length is >= 1 and <= 3 && char.IsAsciiDigit(name[0])
            && name.TakeWhile(char.IsAsciiDigit).Count() is var digits && digits <= 2
            && (digits == name.Length || (digits == name.Length - 1 && char.IsAsciiLetterUpper(name[^1])));
        return name is Offense or Charge || isElement
            ? name
            : throw new DomainException("incident.filled-answer.answer", "A filled-in answer is named by its NIBRS data element, or is an offense or a charge.");
    }

    /// <summary>Codes, numbers and ids only: letters, digits, and the marks that join them. Never a sentence.</summary>
    internal static string CheckValue(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.Length is > 0 and <= ValueMaxLength && text.All(c => char.IsAsciiLetterOrDigit(c) || c is ',' or '.' or '-')
            ? text
            : throw new DomainException("incident.filled-answer.value", $"A filled-in value is a code, a number or an id of 1 to {ValueMaxLength} characters.");
    }
}
