using System.Globalization;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>The lookup log in plain words (roadmap 1G.1, the specification's "Failures in words", "Logged as"): the same on the screen, on paper and in a file.</summary>
public static class LookupLogWords
{
    /// <summary>In place of the record a lookup was run for, when the reader may not see it (D18).</summary>
    public const string RestrictedRecord = "a restricted record";

    /// <summary>In place of what was asked, the reason and "run for", when they may tell a victim's true name behind a pseudonym (D32).</summary>
    public const string ProtectedName = "withheld: a protected name";

    /// <summary>What was asked is in the log, and the key that opens it is gone or it was changed.</summary>
    public const string Unreadable = "what was asked cannot be read any more";

    public static string? Of(LookupWithheld withheld) => withheld switch
    {
        LookupWithheld.None => null,
        LookupWithheld.RestrictedRecord => RestrictedRecord,
        LookupWithheld.ProtectedName => ProtectedName,
        _ => throw new ArgumentOutOfRangeException(nameof(withheld)),
    };

    /// <summary>How it ended. It never says what came back: a record and "no record" read the same.</summary>
    public static string Of(LookupOutcome outcome, LookupRefusal refusal) => outcome switch
    {
        LookupOutcome.Asked => "Under way",
        LookupOutcome.Ended => "Asked",
        LookupOutcome.RefusedByUs => $"Refused, not sent: {Of(refusal)}",
        LookupOutcome.NotConnected => "Not sent: the connection was not live",
        LookupOutcome.NotKnownTaken => "Not known to be taken",
        LookupOutcome.StateRefusedOperator => "Refused by the state: operator",
        LookupOutcome.StateRefusedConnection => "Refused by the state: connection",
        LookupOutcome.StateRefusedRequest => "Refused by the state: request",
        LookupOutcome.RestartedNotSent => "Ended at restart, not sent",
        LookupOutcome.RestartedNotShown => "Ended at restart, answers not shown",
        LookupOutcome.NotLogged => "Not sent: it could not be logged",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };

    private static string Of(LookupRefusal refusal) => refusal switch
    {
        LookupRefusal.None => "no reason kept",
        LookupRefusal.NoOri => "the agency's ORI was not set",
        LookupRefusal.NotAnOperator => "not recorded as an operator",
        LookupRefusal.CertificationExpired => "the certification date had passed",
        LookupRefusal.TrainingExpired => "the year of training had run out",
        LookupRefusal.HourlyLimit => "over the hourly limit",
        LookupRefusal.AgencyBusy => "too many lookups under way",
        LookupRefusal.NotConnected => "the connection was not live",
        _ => throw new ArgumentOutOfRangeException(nameof(refusal)),
    };

    /// <summary>Where one source stands, with what came after its answers were dropped (D35).</summary>
    public static string Of(LookupSource source)
    {
        var state = source.State switch
        {
            LookupSourceState.Waiting => "waiting",
            LookupSourceState.Answered => source.ShownAtUtc is null ? "answered, not shown" : "answered and shown",
            LookupSourceState.NoAnswer => "no answer in time",
            LookupSourceState.Failed => "failed",
            LookupSourceState.NotAsked => "not asked",
            _ => throw new ArgumentOutOfRangeException(nameof(source)),
        };
        return source.ArrivedAfterUtc is null ? state : $"{state}; more arrived after the answers were dropped";
    }

    /// <summary>What was asked, each field by the name the form gives it.</summary>
    public static string Of(LookupFields asked)
    {
        var said = new List<string>();
        Add("Name", string.Join(", ", new[] { asked.LastName, Joined(asked.FirstName, asked.MiddleName) }.Where(p => !string.IsNullOrEmpty(p))));
        Add("Date of birth", asked.DateOfBirth?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture));
        Add("Sex", asked.Sex);
        Add("Race", asked.Race);
        Add("Social Security number", asked.SocialSecurityNumber);
        Add("FBI number", asked.FbiNumber);
        Add("State ID number", asked.StateIdNumber);
        Add("Driver license", Joined(asked.DriversLicenseNumber, asked.DriversLicenseState));
        Add("Plate", Joined(asked.PlateNumber, asked.PlateState));
        Add("VIN", asked.Vin);
        Add("Serial number", asked.SerialNumber);
        Add("Owner-applied number", asked.OwnerAppliedNumber);
        Add("Gun make", asked.GunMake);
        Add("Article type", asked.ArticleType);
        Add("Boat registration", asked.BoatRegistrationNumber);
        Add("Hull number", asked.HullNumber);
        return string.Join("; ", said);

        void Add(string label, string? value)
        {
            if (!string.IsNullOrEmpty(value))
                said.Add($"{label} {value}");
        }

        static string Joined(string? first, string? second) => string.Join(' ', new[] { first, second }.Where(p => !string.IsNullOrEmpty(p)));
    }

    /// <summary>A kind of record a lookup is run for, as a print names it.</summary>
    public static string OfRecordType(string type) => type switch
    {
        AuditSubjects.Incident => "Incident",
        AuditSubjects.Arrest => "Arrest",
        AuditSubjects.Citation => "Citation",
        AuditSubjects.FieldContact => "Field contact",
        AuditSubjects.Case => "Case",
        AuditSubjects.Warrant => "Warrant",
        AuditSubjects.EvidenceItem => "Evidence item",
        AuditSubjects.CallForService => "Call",
        _ => type,
    };
}
