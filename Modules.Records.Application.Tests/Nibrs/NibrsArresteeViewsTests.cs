using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Tests.Nibrs;

/// <summary>
/// The incident's NIBRS view shows an arrestee's details only to a reader who may open the arrests
/// and citations behind it (specification, "What each view shows to whom"). Otherwise its findings
/// collapse into one with neither the rule nor the details, and which record is the primary is not said.
/// </summary>
public sealed class NibrsArresteeViewsTests
{
    private static readonly Guid IncidentId = Guid.NewGuid();

    private sealed class Reader(params string[] permissions) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) => permissions.Contains(permission);
        public bool IsDemoUser => false;
    }

    private static NibrsArrestRecord Record(NibrsArrestSourceKind kind, Guid person, string number, string age = "16") =>
        new(kind, Guid.NewGuid(), 10000, number, person, new DateTime(2026, 6, 16, 15, 0, 0, DateTimeKind.Utc), new DateOnly(2026, 6, 16), true,
            new NibrsArresteeDetails
            {
                TypeOfArrest = kind == NibrsArrestSourceKind.Arrest ? "O" : null, ArrestOffenseCode = "13A",
                ArmedWith = [new NibrsWeapon("01")], Age = age, Sex = "M", Race = "W",
            },
            [], [IncidentId], null);

    private static IReadOnlyList<NibrsArrestee> Arrestees(params NibrsArrestRecord[] records)
    {
        var incidents = new Dictionary<Guid, NibrsLinkedIncident> { [IncidentId] = new(IncidentId, 1, "26-000100", true, new DateOnly(2026, 6, 15)) };
        return NibrsApprehensions.ArresteesOn(IncidentId, NibrsApprehensions.Group(records).Select(a => (a, NibrsApprehensions.Classify(a, incidents))));
    }

    [Fact]
    public void AReaderOfArrests_SeesTheArresteesDetails()
    {
        var dto = Assert.Single(NibrsArresteeViews.ForIncident(Arrestees(Record(NibrsArrestSourceKind.Arrest, Guid.NewGuid(), "AR-1")),
            new Reader(Permissions.ArrestRead)));

        Assert.True(dto.CanOpen);
        Assert.Equal("16", dto.Details!.Age);
        Assert.Equal("AR-1", dto.TransactionNumber);
        // The codes' meanings, for the screen to show without a list of its own.
        Assert.Equal("Not Applicable", dto.MultipleArresteeMeaning);
        Assert.Equal("On-View Arrest (without a warrant or previous incident report)", dto.TypeOfArrestMeaning);
        Assert.Equal("13A Aggravated Assault", dto.ArrestOffenseLabel);
    }

    [Fact]
    public void AGroupBArrestOffense_IsNamedToo_AndAnUnknownCodeIsShownAsItIs()
    {
        var record = Record(NibrsArrestSourceKind.Arrest, Guid.NewGuid(), "AR-1");
        string? Label(string code) => Assert.Single(NibrsArresteeViews.ForIncident(
            Arrestees(record with { Details = record.Details with { ArrestOffenseCode = code } }), new Reader(Permissions.ArrestRead))).ArrestOffenseLabel;

        Assert.Equal("90D Driving Under the Influence", Label("90D"));
        Assert.Equal("ZZZ", Label("ZZZ"));
    }

    [Fact]
    public void AReaderWhoMayNotOpenArrests_SeesOnlyTheSequenceNumber()
    {
        var dto = Assert.Single(NibrsArresteeViews.ForIncident(Arrestees(Record(NibrsArrestSourceKind.Arrest, Guid.NewGuid(), "AR-1")),
            new Reader(Permissions.IncidentRead, Permissions.CitationRead)));

        Assert.False(dto.CanOpen);
        Assert.Equal("01", dto.SequenceLabel);
        Assert.Null(dto.Details);
        Assert.Null(dto.TransactionNumber);
        Assert.Null(dto.RecordId);
        Assert.Contains("a record you cannot open", dto.Label);
        // DE 44 is the incident's and stays; the type of arrest and the offense are the record's and go with it.
        Assert.Equal("Not Applicable", dto.MultipleArresteeMeaning);
        Assert.Null(dto.TypeOfArrestMeaning);
        Assert.Null(dto.ArrestOffenseLabel);
    }

    [Fact]
    public void AnApprehensionWithACitation_NeedsBothPermissions()
    {
        var person = Guid.NewGuid();
        var arrestees = Arrestees(Record(NibrsArrestSourceKind.Arrest, person, "AR-1"), Record(NibrsArrestSourceKind.Citation, person, "CT-1"));

        Assert.False(Assert.Single(NibrsArresteeViews.ForIncident(arrestees, new Reader(Permissions.ArrestRead))).CanOpen);
        Assert.True(Assert.Single(NibrsArresteeViews.ForIncident(arrestees, new Reader(Permissions.ArrestRead, Permissions.CitationRead))).CanOpen);
    }

    [Fact]
    public void AFindingAboutAHiddenArrestee_KeepsNeitherItsRuleNorItsDetails()
    {
        var arrestees = Arrestees(Record(NibrsArrestSourceKind.Arrest, Guid.NewGuid(), "AR-SECRET-1"));
        var finding = new NibrsFinding("652", NibrsFindingSeverity.Error, "Arrestee", arrestees[0].Primary.Id, "Arrestee 01: Arrest AR-SECRET-1",
            "The arrestee is under 18 (16), so enter the disposition.");

        var warning = finding with { ErrorNumber = "1601", Severity = NibrsFindingSeverity.Warning, Message = "Under 3." };

        var shown = Assert.Single(NibrsArresteeViews.Redact([finding, warning], arrestees, [], new Reader(Permissions.IncidentRead)));

        // Neither the rule (652 says "under 18") nor the age reaches a reader who may not open the arrest.
        Assert.Equal((string.Empty, NibrsFindingSeverity.Error), (shown.ErrorNumber, shown.Severity));
        Assert.Contains("1 error and 1 warning", shown.Message);
        foreach (var leak in new[] { "AR-SECRET-1", "16", "18", "under", "juvenile" })
        {
            Assert.DoesNotContain(leak, shown.ItemLabel, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(leak, shown.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ARecordList_SaysWhichIsThePrimaryOnlyToAReaderWhoMayOpenThemAll()
    {
        // The arrest is the primary (DE 41 to 52 come from it); a citation reader is not told that.
        var person = Guid.NewGuid();
        var arrest = Record(NibrsArrestSourceKind.Arrest, person, "AR-1");
        var citation = Record(NibrsArrestSourceKind.Citation, person, "CT-1");
        var apprehension = Assert.Single(NibrsApprehensions.Group([citation, arrest]));

        var citationOnly = Assert.Single(NibrsArresteeViews.Records(apprehension, new Reader(Permissions.CitationRead)));
        Assert.Equal(("CT-1", (bool?)null), (citationOnly.Number, citationOnly.IsPrimary));

        var all = NibrsArresteeViews.Records(apprehension, new Reader(Permissions.ArrestRead, Permissions.CitationRead));
        Assert.Equal([("AR-1", (bool?)true), ("CT-1", false)], all.Select(r => (r.Number, r.IsPrimary)));
    }

    [Fact]
    public void FindingsAboutVisibleArrestees_AreUnchanged()
    {
        var arrestees = Arrestees(Record(NibrsArrestSourceKind.Arrest, Guid.NewGuid(), "AR-1"));
        var finding = new NibrsFinding("652", NibrsFindingSeverity.Error, "Arrestee", arrestees[0].Primary.Id, "Arrestee 01: Arrest AR-1", "Detail");

        Assert.Same(finding, Assert.Single(NibrsArresteeViews.Redact([finding], arrestees, [], new Reader(Permissions.ArrestRead))));
    }
}
