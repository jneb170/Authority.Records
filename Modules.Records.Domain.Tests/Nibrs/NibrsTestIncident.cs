using Modules.Records.Domain.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>Builds draft incidents with NIBRS segments for the NIBRS tests.</summary>
internal static class NibrsTestIncident
{
    public static readonly Guid UserId = Guid.NewGuid();
    public static readonly IModificationContext Context = new TestContext(UserId);

    /// <summary>
    /// An Oklahoma agency with a valid ORI, with no incident date, that does not report cargo theft:
    /// the date, cargo theft and Texas addendum rules stay out of the tests of the FBI's rules. Their
    /// own tests pass a context (Texas for the addendum).
    /// </summary>
    public static readonly NibrsCheckContext CheckContext =
        NibrsCheckContext.ForTests(state: StateProfile.FromConfigValue("OK"), ori: "OK0000000", reportsCargoTheft: false);

    /// <summary>As <see cref="CheckContext"/>, for a Texas agency: the Texas addendum's rules run.</summary>
    public static readonly NibrsCheckContext TexasContext = NibrsCheckContext.ForTests(reportsCargoTheft: false);

    /// <summary>Runs the NIBRS check with <paramref name="context"/>, or <see cref="CheckContext"/>.</summary>
    public static IReadOnlyList<NibrsFinding> Check(Incident incident, NibrsCheckContext? context = null) =>
        NibrsIncidentCheck.Run(incident, context ?? CheckContext);

    public static Incident Create(DateTime? occurredOn = null, string incidentNum = "26-000100")
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { IncidentNum = incidentNum, LocalNum = "", Description = "Test", CFSNum = "" },
        });

        if (occurredOn is not null)
            incident.UpdateDetails(incident.Details, occurredOn, Context);

        incident.ClearDomainEvents();
        return incident;
    }

    /// <summary>A complete offense: completed, no substances, no bias, at a residence, with the given weapons.</summary>
    public static IncidentOffenseDetails Offense(
        string? attemptedCompleted = "C",
        string? location = "20",
        string[]? weapons = null,
        string[]? activities = null,
        string? methodOfEntry = null,
        int? premises = null,
        string[]? bias = null) => new()
    {
        AttemptedCompleted = attemptedCompleted,
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = bias ?? ["88"],
        LocationType = location,
        Weapons = (weapons ?? []).Select(NibrsWeapon.Parse).ToList(),
        CriminalActivities = activities ?? [],
        MethodOfEntry = methodOfEntry,
        PremisesEntered = premises,
    };

    /// <summary>An individual victim with known age, sex and race.</summary>
    public static IncidentVictimDetails Person(
        string[] offenses,
        string? age = "30",
        string? sex = "F",
        string? race = "W",
        string[]? injuries = null,
        string[]? circumstances = null,
        (int Offender, string Code)[]? relationships = null,
        string type = "I") => new()
    {
        VictimType = type,
        OffenseCodes = offenses,
        Age = age,
        Sex = sex,
        Race = race,
        Injuries = injuries ?? [],
        Circumstances = circumstances ?? [],
        Relationships = (relationships ?? []).Select(r => new NibrsRelationship(r.Offender, r.Code)).ToList(),
    };

    public static IncidentVictimDetails NonPerson(string type, params string[] offenses) => new()
    {
        VictimType = type,
        OffenseCodes = offenses,
    };

    public static IncidentOffenderDetails Offender(string? age = "25", string? sex = "M", string? race = "B") => new()
    {
        Age = age,
        Sex = sex,
        Race = race,
    };

    private sealed class TestContext(Guid userId) : IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
