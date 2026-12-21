using Authority.Records.Testing;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Citations.Commands.LinkCitationToIncident;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Api;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// NIBRS over HTTP (roadmap 1.2, PRs 6a, 6b and 6c): the incident's NIBRS view, its offense, victim and offender segments
/// and its administrative and Texas answers under the incident's lock rules, an arrest's and a citation's arrestee
/// report and link flag under their own edit rules, recording the state's acceptance and deletion, and the work queue.
/// The routes send the requests the pages send, so the permissions, locks, the Texas gate and what each reader is
/// shown are the server's. Some tests arrange records through the same MediatR requests, sent as an API request would
/// send them (<see cref="ApiTestHost.SendAsAsync{T}"/>).
/// </summary>
public sealed class NibrsApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly IncidentOffenseDetails Robbery = new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "13",
        Weapons = [new NibrsWeapon("12")],
    };

    /// <summary>A date the agency's calendar has reached, whatever its zone.</summary>
    private static string Yesterday => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1).ToString("yyyy-MM-dd");

    private static object Clearance(string code = "D") =>
        new { code, date = Yesterday, conditionsConfirmed = true, reason = "The victim declined to cooperate." };

    private static object Line(int victim = 1, int offender = 1, params string[] codes) =>
        new { victimSequenceNumber = victim, offenderSequenceNumber = offender, codes = codes.Length == 0 ? ["01"] : codes };

    /// <summary>An open incident that reports a robbery (120), so it is a Group A report the state can accept.</summary>
    private async Task<Guid> ReportedIncidentAsync(ApiClient client, TestAccount account, string description = "Robbery at a store")
    {
        var id = await CreateCompleteIncidentAsync(client, description);
        await host.SendAsAsync(account, new SaveIncidentOffenseCommand(id, null, "120", Robbery));
        await host.SetIncidentStatusAsync(id, RecordStatus.Open);
        return id;
    }

    private static async Task<JsonElement> NibrsAsync(ApiClient client, Guid id) =>
        await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}/nibrs"));

    private static async Task<JsonElement> ReportStatusAsync(ApiClient client, Guid id) =>
        (await NibrsAsync(client, id)).GetProperty("reportStatus");

    private static async Task<string> FingerprintAsync(ApiClient client, Guid id) =>
        (await ReportStatusAsync(client, id)).GetProperty("currentFingerprint").GetString()!;

    private static Task<HttpResponseMessage> AcceptAsync(ApiClient client, Guid id, string fingerprint, string? reference = null) =>
        client.PostAsync($"/api/v1/incidents/{id}/nibrs/acceptance", new { expectedFingerprint = fingerprint, acceptedOn = Yesterday, reference });

    private static IEnumerable<JsonElement> Items(JsonElement page) => page.GetProperty("items").EnumerateArray();

    /// <summary>Every route of this slice with a body that passes its validator, for the checks every route shares.</summary>
    private static IEnumerable<(HttpMethod Method, string Url, object? Body)> Routes(Guid incidentId)
    {
        var nibrs = $"/api/v1/incidents/{incidentId}/nibrs";
        var line = $"{nibrs}/texas/sexual-assault/{Guid.NewGuid()}";
        yield return (HttpMethod.Get, nibrs, null);
        yield return (HttpMethod.Put, $"{nibrs}/cargo-theft", new { cargoTheft = true });
        yield return (HttpMethod.Put, $"{nibrs}/clearance", Clearance());
        yield return (HttpMethod.Post, $"{nibrs}/clearance/removal", new { reason = "Entered in error." });
        yield return (HttpMethod.Put, $"{nibrs}/texas/family-violence", new { @override = true });
        yield return (HttpMethod.Put, $"{nibrs}/texas/drug-seizure", DrugSeizure());
        yield return (HttpMethod.Post, $"{nibrs}/texas/sexual-assault", Line());
        yield return (HttpMethod.Put, line, Line());
        yield return (HttpMethod.Delete, line, null);
        yield return (HttpMethod.Post, $"{nibrs}/acceptance", new { expectedFingerprint = "v1:00", acceptedOn = Yesterday });
        yield return (HttpMethod.Post, $"{nibrs}/deletion", new { deletedOn = Yesterday });
        foreach (var route in SegmentRoutes(incidentId))
            yield return route;
    }

    /// <summary>The offense, victim and offender writes (#181), each with a body that passes its validator.</summary>
    private static IEnumerable<(HttpMethod Method, string Url, object? Body)> SegmentRoutes(Guid incidentId)
    {
        var nibrs = $"/api/v1/incidents/{incidentId}/nibrs";
        var offense = new { offenseCode = "120", details = Robbery };
        yield return (HttpMethod.Post, $"{nibrs}/offenses", offense);
        yield return (HttpMethod.Post, $"{nibrs}/offenses/from-charges", null);
        yield return (HttpMethod.Put, $"{nibrs}/offenses/{Guid.NewGuid()}", offense);
        yield return (HttpMethod.Delete, $"{nibrs}/offenses/{Guid.NewGuid()}", null);
        yield return (HttpMethod.Post, $"{nibrs}/victims", new { victimType = "B" });
        yield return (HttpMethod.Put, $"{nibrs}/victims/{Guid.NewGuid()}", new { details = new { victimType = "B" } });
        yield return (HttpMethod.Delete, $"{nibrs}/victims/{Guid.NewGuid()}", null);
        yield return (HttpMethod.Post, $"{nibrs}/offenders", new { age = "30" });
        yield return (HttpMethod.Post, $"{nibrs}/offenders/unknown", null);
        yield return (HttpMethod.Put, $"{nibrs}/offenders/{Guid.NewGuid()}", new { details = new { age = "30" } });
        yield return (HttpMethod.Delete, $"{nibrs}/offenders/{Guid.NewGuid()}", null);
        // Roadmap 1.10N PR 3: an offense's property answer and the incident's drug choice.
        yield return (HttpMethod.Put, $"{nibrs}/offenses/{Guid.NewGuid()}/property-loss", new { propertyLoss = "1" });
        yield return (HttpMethod.Put, $"{nibrs}/drug-priority", new { drugTypes = new[] { "E" } });
    }

    /// <summary>An arrest's or a citation's <c>/nibrs</c> routes, each with a body that passes its validator.</summary>
    private static IEnumerable<(HttpMethod Method, string Url, object? Body)> ArresteeRoutes(string record, Guid id, Guid incidentId)
    {
        var nibrs = $"/api/v1/{record}/{id}/nibrs";
        yield return (HttpMethod.Get, nibrs, null);
        yield return (HttpMethod.Put, nibrs, new { sex = "M" });
        yield return (HttpMethod.Put, $"{nibrs}/links/{incidentId}", new { reportAsArrestee = false });
        yield return (HttpMethod.Post, $"{nibrs}/acceptance", new { expectedFingerprint = "v1:00", acceptedOn = Yesterday });
        yield return (HttpMethod.Post, $"{nibrs}/deletion", new { deletedOn = Yesterday });
    }

    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheView_AnswersTheQuery_AndGivesTheFingerprintOnlyToAHolderOfNibrsReport()
    {
        var recordsAccount = await host.CreateUserAsync(RoleNames.Records);
        using var records = await host.SignedInAsync(recordsAccount);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await ReportedIncidentAsync(records, recordsAccount);

        var view = await NibrsAsync(records, id);
        Assert.Equal(id, view.GetProperty("incidentId").GetGuid());
        Assert.Equal("120", Assert.Single(view.GetProperty("offenses").EnumerateArray()).GetProperty("offenseCode").GetString());
        Assert.Equal("TX", view.GetProperty("administrative").GetProperty("stateCode").GetString());
        Assert.Equal(JsonValueKind.Object, view.GetProperty("texas").ValueKind);
        // The NIBRS enumerations are strings over HTTP.
        Assert.All(view.GetProperty("findings").EnumerateArray(),
            f => Assert.Contains(f.GetProperty("severity").GetString(), new[] { "Error", "Warning" }));
        var status = view.GetProperty("reportStatus");
        Assert.Equal(("Incident", "GroupAIncident", true), (status.GetProperty("sourceKind").GetString(),
            status.GetProperty("reportType").GetString(), status.GetProperty("isReported").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, status.GetProperty("status").ValueKind);
        Assert.StartsWith("v", status.GetProperty("currentFingerprint").GetString());

        // A reader without nibrs.report sees the status, never the fingerprint: it hashes data they may not see.
        var withoutReport = await ReportStatusAsync(officer, id);
        Assert.True(withoutReport.GetProperty("isReported").GetBoolean());
        Assert.Equal(JsonValueKind.Null, withoutReport.GetProperty("currentFingerprint").ValueKind);
    }

    [Fact]
    public async Task EachFinding_NamesItsSource_AndADpsRuleIsFoundOnlyInATexasAgency()
    {
        // A robbery with weapon 99 = None: DPS refuses it in Texas (T-221), the FBI's own edits do not.
        var unarmedRobbery = new { offenseCode = "120", details = Robbery with { Weapons = [new NibrsWeapon("99")] } };
        var oklahoma = Guid.NewGuid();
        await host.SetAgencySettingAsync(oklahoma, ConfigurationKeys.AgencyState, "OK");

        foreach (var (agency, texas) in new[] { (ApiTestHost.AgencyA, true), (oklahoma, false) })
        {
            using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
            var id = await CreateIncidentAsync(officer);
            await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/nibrs/offenses", unarmedRobbery), HttpStatusCode.Created);

            var findings = (await NibrsAsync(officer, id)).GetProperty("findings").EnumerateArray().ToList();
            Assert.NotEmpty(findings);
            Assert.All(findings, f => Assert.Equal(NibrsRules.Describe(f.GetProperty("errorNumber").GetString()!), f.GetProperty("sourceLabel").GetString()));
            Assert.Contains(findings, f => f.GetProperty("sourceLabel").GetString()!.StartsWith("FBI error ", StringComparison.Ordinal));
            if (texas)
                Assert.Contains(findings, f => f.GetProperty("errorNumber").GetString() == "T-221" && f.GetProperty("sourceLabel").GetString() == "DPS error T-221");
            else
            {
                Assert.DoesNotContain(findings, f => f.GetProperty("errorNumber").GetString()!.StartsWith("T-", StringComparison.Ordinal));
                Assert.DoesNotContain(findings, f => f.GetProperty("sourceLabel").GetString()!.StartsWith("DPS", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public async Task TheCodeLists_AreTheTablesTheSavesAndTheCheckApply()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var lists = await JsonAsync(await officer.GetAsync("/api/v1/nibrs/code-lists"));

        // DE 6: the Group A offenses an incident reports, each with the fields it uses.
        var offenses = lists.GetProperty("offenses").EnumerateArray().ToDictionary(o => o.GetProperty("code").GetString()!);
        Assert.Equal(NibrsOffenseFields.IncidentOffenses.Select(o => o.Code), offenses.Keys);
        foreach (var offense in NibrsOffenseFields.IncidentOffenses)
        {
            var json = offenses[offense.Code];
            string[] code = [offense.Code];
            Assert.Equal(offense.Name, json.GetProperty("name").GetString());
            Assert.Equal(offense.CrimeAgainst, json.GetProperty("crimeAgainst").GetString());
            Assert.Equal(NibrsOffenseFields.MustBeCompleted(offense.Code), json.GetProperty("mustBeCompleted").GetBoolean());
            Assert.Equal(NibrsOffenseFields.AllowsCyberspace(offense.Code), json.GetProperty("allowsCyberspace").GetBoolean());
            Assert.Equal(NibrsOffenseFields.UsesMethodOfEntry(offense.Code), json.GetProperty("usesMethodOfEntry").GetBoolean());
            Assert.Equal(NibrsOffenseFields.PremisesEnteredLocationTypes(offense.Code).Order(), Strings(json, "premisesEnteredLocationTypes"));
            Assert.Equal(NibrsOffenseFields.UsesWeapons(offense.Code), json.GetProperty("usesWeapons").GetBoolean());
            Assert.Equal(NibrsOffenseFields.WeaponsNotAllowed(offense.Code).Order(), Strings(json, "weaponsNotAllowed").Order());
            Assert.Equal(NibrsOffenseFields.OnlyBiasMotivations(offense.Code).Order(), Strings(json, "onlyBiasMotivations").Order());
            Assert.Equal(NibrsOffenseFields.CriminalActivities(offense.Code).Select(c => c.Code), Strings(json, "criminalActivities"));
            Assert.Equal(NibrsOffenseFields.RequiresCriminalActivity(offense.Code), json.GetProperty("requiresCriminalActivity").GetBoolean());
            Assert.Equal(NibrsOffenseFields.UsesInjury(code), json.GetProperty("usesInjury").GetBoolean());
            Assert.Equal(NibrsOffenseFields.Circumstances(code).Select(c => c.Code), Strings(json, "circumstances"));
            Assert.Equal(NibrsOffenseFields.AllowsOfficerVictim(code), json.GetProperty("allowsOfficerVictim").GetBoolean());
            Assert.Equal(NibrsOffenseFields.RequiresRelationships(code), json.GetProperty("requiresRelationships").GetBoolean());
        }
        Assert.Equal(["14", "19"], Strings(offenses["220"], "premisesEnteredLocationTypes"));
        Assert.Equal(["20", "21"], Strings(offenses["09C"], "circumstances"));
        Assert.Equal(["99"], Strings(offenses["09A"], "weaponsNotAllowed"));
        Assert.Equal(["11", "12", "13", "14", "15"], Strings(offenses["13B"], "weaponsNotAllowed"));
        Assert.Equal(["88"], Strings(offenses["09C"], "onlyBiasMotivations"));
        Assert.Empty(Strings(offenses["13A"], "onlyBiasMotivations"));

        // Each list is the domain's, in its order, with how many values the save takes and which stand alone.
        foreach (var (property, list, max) in new (string, NibrsCodeList, int)[]
                 {
                     ("clearedExceptionally", NibrsCodes.ClearedExceptionally, 1),
                     ("attemptedCompleted", NibrsCodes.AttemptedCompleted, 1),
                     ("offenderSuspectedOfUsing", NibrsCodes.OffenderSuspectedOfUsing, NibrsCodeRules.MaxSuspectedOfUsing),
                     ("biasMotivation", NibrsCodes.BiasMotivation, NibrsCodeRules.MaxBiasMotivations),
                     ("locationType", NibrsCodes.LocationType, 1),
                     ("methodOfEntry", NibrsCodes.MethodOfEntry, 1),
                     ("criminalActivity", NibrsCodes.CriminalActivity, NibrsCodeRules.MaxCriminalActivities),
                     ("weaponForce", NibrsCodes.WeaponForce, NibrsCodeRules.MaxWeapons),
                     ("victimType", NibrsCodes.VictimType, 1),
                     ("officerActivity", NibrsCodes.OfficerActivity, 1),
                     ("officerAssignment", NibrsCodes.OfficerAssignment, 1),
                     ("sex", NibrsCodes.Sex, 1),
                     ("race", NibrsCodes.Race, 1),
                     ("ethnicity", NibrsCodes.Ethnicity, 1),
                     ("residentStatus", NibrsCodes.ResidentStatus, 1),
                     ("circumstances", NibrsCodes.Circumstances, NibrsCodeRules.MaxCircumstances),
                     ("justifiableHomicideCircumstance", NibrsCodes.JustifiableHomicideCircumstance, 1),
                     ("injury", NibrsCodes.Injury, NibrsCodeRules.MaxInjuries),
                     ("relationship", NibrsCodes.Relationship, 1),
                 })
        {
            var json = lists.GetProperty(property);
            Assert.Equal(list.DataElement, json.GetProperty("dataElement").GetString());
            Assert.Equal(list.Name, json.GetProperty("name").GetString());
            Assert.Equal(list.Codes.Select(c => (c.Code, c.Meaning)),
                json.GetProperty("codes").EnumerateArray().Select(c => (c.GetProperty("code").GetString()!, c.GetProperty("meaning").GetString()!)));
            Assert.Equal(max, json.GetProperty("maxValues").GetInt32());
            Assert.Equal(max == 1 ? [] : list.Codes.Select(c => c.Code).Where(c => NibrsCodeRules.StandsAlone(list, c)), Strings(json, "standAlone"));
            Assert.Equal(list.Default, json.GetProperty("default").GetString());
        }
        // A new offense starts as Completed (the owner's ruling on #497); every other list starts blank.
        Assert.Equal("C", lists.GetProperty("attemptedCompleted").GetProperty("default").GetString());
        Assert.Equal(JsonValueKind.Null, lists.GetProperty("locationType").GetProperty("default").ValueKind);
        Assert.Equal(["10", "20", "21", "30", "31", "32", "33", "34"], Strings(lists.GetProperty("circumstances"), "standAlone"));
        var exclusion = Assert.Single(lists.GetProperty("criminalActivity").GetProperty("exclusions").EnumerateArray());
        Assert.Equal("N", exclusion.GetProperty("code").GetString());
        Assert.Equal(["G", "J"], Strings(exclusion, "notWith"));
        Assert.Empty(lists.GetProperty("weaponForce").GetProperty("exclusions").EnumerateArray());

        var rules = lists.GetProperty("rules");
        Assert.Equal(NibrsCodes.CyberspaceLocationType, rules.GetProperty("cyberspaceLocationType").GetString());
        Assert.Equal(["11", "12", "13", "14", "15"], Strings(rules, "automaticWeapons"));
        Assert.Equal(["I", "L"], Strings(rules, "personVictimTypes"));
        Assert.Equal(["B", "F", "G", "R", "O"], Strings(rules, "organizationVictimTypes"));
        // The type map, in the organization types' own order; School, HealthCare, Nonprofit and Other suggest nothing.
        Assert.Equal(["Business:B", "FinancialInstitution:F", "Government:G", "LawEnforcementAgency:G", "Religious:R"],
            rules.GetProperty("suggestedVictimTypes").EnumerateArray()
                .Select(s => $"{s.GetProperty("organizationType").GetString()}:{s.GetProperty("victimType").GetString()}"));
        Assert.Equal(("L", "S"), (rules.GetProperty("officerVictimType").GetString(), rules.GetProperty("societyVictimType").GetString()));
        Assert.Equal(["20", "21"], Strings(rules, "justifiableHomicideCircumstances"));
        Assert.Equal((IncidentOffense.MaxPerIncident, IncidentVictim.MaxPerIncident, IncidentOffender.MaxPerIncident, IncidentVictim.MaxOffenses,
                IncidentVictim.MaxRelationships),
            (rules.GetProperty("maxOffenses").GetInt32(), rules.GetProperty("maxVictims").GetInt32(), rules.GetProperty("maxOffenders").GetInt32(),
                rules.GetProperty("maxOffensesPerVictim").GetInt32(), rules.GetProperty("maxRelationships").GetInt32()));

        Assert.Equal(NibrsAge.Codes.Codes.Select(c => c.Code), rules.GetProperty("ageCodes").GetProperty("codes").EnumerateArray().Select(c => c.GetProperty("code").GetString()));
        Assert.Equal(["NN", "NB", "BB"], Strings(rules, "victimOnlyAgeCodes"));
        Assert.Equal((IncidentOffense.MaxPremisesEntered, NibrsSettings.OriLength, Incident.ClearanceReasonMaxLength),
            (rules.GetProperty("maxPremisesEntered").GetInt32(), rules.GetProperty("oriLength").GetInt32(), rules.GetProperty("clearanceReasonMaxLength").GetInt32()));
        Assert.Equal(NibrsCodes.ExceptionalClearanceConditions, Strings(rules, "exceptionalClearanceConditions"));
        Assert.Equal(4, NibrsCodes.ExceptionalClearanceConditions.Count);

        // The default agency is in Texas: the Segment 9 codes come with the lists.
        var texas = lists.GetProperty("texas");
        Assert.Equal(TexasNibrsCodes.SexOffense.Codes.Select(c => c.Code),
            texas.GetProperty("sexOffense").GetProperty("codes").EnumerateArray().Select(c => c.GetProperty("code").GetString()));
        Assert.Equal(TexasNibrsCodes.MaxSexOffenseCodes, texas.GetProperty("sexOffense").GetProperty("maxValues").GetInt32());
        Assert.Equal(["03", "06", "08"], Strings(texas, "extendedCodes"));
        Assert.Equal((TexasNibrsCodes.MaxExtendedWeapons, TexasNibrsCodes.MaxExtendedInjuries, TexasNibrsCodes.MaxExtendedSuspectedOfUsing,
                TexasNibrsCodes.MaxExtendedBias),
            (texas.GetProperty("maxExtendedWeapons").GetInt32(), texas.GetProperty("maxExtendedInjuries").GetInt32(),
                texas.GetProperty("maxExtendedSuspectedOfUsing").GetInt32(), texas.GetProperty("maxExtendedBias").GetInt32()));
        // Segment 8's drug seizure codes (roadmap 1.10N PR 5a).
        static IEnumerable<string?> Codes(JsonElement list) => list.GetProperty("codes").EnumerateArray().Select(c => c.GetProperty("code").GetString());
        Assert.Equal(["1", "2", "3", "4"], Codes(texas.GetProperty("marijuanaFieldType")));
        Assert.Equal(["1", "2", "3", "4", "5", "6"], Codes(texas.GetProperty("labDrugType")));
        Assert.Equal(["GM", "KG", "OZ", "LB", "ML", "LT", "FO", "GL"], Codes(texas.GetProperty("precursorMeasurement")));
        Assert.Equal((9, 6, 9_999_999), (texas.GetProperty("maxSeizureCount").GetInt32(), texas.GetProperty("maxPrecursors").GetInt32(),
            texas.GetProperty("maxPrecursorQuantity").GetInt32()));
        // A Segment 9 line's own numbers (T-904, T-905), as its validator bounds them.
        Assert.Equal((999, 99), (texas.GetProperty("maxVictimSequence").GetInt32(), texas.GetProperty("maxOffenderSequence").GetInt32()));
    }

    [Fact]
    public async Task TheCodeLists_HaveNoTexasPartOutsideTexas_AndNeedIncidentRead()
    {
        using var texan = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var texasLists = await JsonAsync(await texan.GetAsync("/api/v1/nibrs/code-lists"));

        var oklahoma = Guid.NewGuid();
        await host.SetAgencySettingAsync(oklahoma, ConfigurationKeys.AgencyState, "OK");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, oklahoma));
        var lists = await JsonAsync(await officer.GetAsync("/api/v1/nibrs/code-lists"));

        // No DPS code outside Texas; the FBI's lists are the same for every state.
        Assert.Equal(JsonValueKind.Null, lists.GetProperty("texas").ValueKind);
        Assert.DoesNotContain("Penal Code", lists.GetRawText());
        foreach (var property in texasLists.EnumerateObject().Where(p => p.Name != "texas"))
            Assert.Equal(property.Value.GetRawText(), lists.GetProperty(property.Name).GetRawText());

        // incident.read, as the NIBRS view: every default role holds it, so an agency's edited role takes it away.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Dispatcher,
            RolePermissions.For(RoleNames.Dispatcher).Where(p => p != Permissions.IncidentRead).ToArray());
        using var withoutRead = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await withoutRead.GetAsync("/api/v1/nibrs/code-lists"), HttpStatusCode.Forbidden)));
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher));
        Assert.Equal(HttpStatusCode.OK, (await dispatcher.GetAsync("/api/v1/nibrs/code-lists")).StatusCode);
    }

    [Fact]
    public async Task ACitationsCodeLists_AreTheArresteeTablesTheSaveApplies_AndNeedCitationReadNotIncidentRead()
    {
        // A role that reads citations but not incidents (an agency's edited Officer role): the incident's lists refuse
        // it, the citation's are its own (classic retirement B6, the React citation's NIBRS section).
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead).ToArray());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/nibrs/code-lists")).StatusCode);
        var lists = await JsonAsync(await officer.GetAsync("/api/v1/citations/nibrs/code-lists"));

        // DE 45: every current offense an arrest takes, Group A and B, none federal-only, not 09C (error 670).
        var offenses = lists.GetProperty("arrestOffenses").EnumerateArray().Select(o => o.GetProperty("code").GetString()!).ToArray();
        Assert.Equal(NibrsOffenses.All.Where(o => !o.FederalOnly && o.Code != "09C").Select(o => o.Code), offenses);
        Assert.Contains("90Z", offenses);
        Assert.Equal("Group B", lists.GetProperty("arrestOffenses").EnumerateArray()
            .Single(o => o.GetProperty("code").GetString() == "90D").GetProperty("group").GetString());

        // The lists the validator checks, with their meanings: DE 46 takes two, 01 alone; an arrestee takes no infant age.
        var armed = lists.GetProperty("armedWith");
        Assert.Equal(2, armed.GetProperty("maxValues").GetInt32());
        Assert.Equal(["01"], Strings(armed, "standAlone"));
        Assert.Equal(NibrsCodes.ArresteeArmedWith.Codes.Select(c => c.Code), Codes(armed));
        Assert.Equal(["11", "12", "13", "14", "15"], Strings(lists, "automaticWeapons"));
        Assert.Equal(NibrsAge.Codes.Codes.Select(c => c.Code).Where(c => !NibrsAge.VictimOnlyCodes.Contains(c)), Codes(lists.GetProperty("ageCodes")));
        Assert.Equal(NibrsArrestTypes.All.Codes.Select(c => c.Code), Codes(lists.GetProperty("typeOfArrest")));
        Assert.Equal(NibrsCodes.MultipleArresteeSegments.Codes.Select(c => c.Code), Codes(lists.GetProperty("multipleArresteeSegments")));
        Assert.Equal(NibrsCodes.ArresteeResidentStatus.Codes.Select(c => c.Code), Codes(lists.GetProperty("residentStatus")));
        Assert.Equal(NibrsCodes.JuvenileDisposition.Codes.Select(c => c.Code), Codes(lists.GetProperty("juvenileDisposition")));
        Assert.Equal(NibrsCodes.Sex.Codes.Select(c => c.Code), Codes(lists.GetProperty("sex")));
        Assert.Equal("Summoned/Cited (not taken into custody)", lists.GetProperty("typeOfArrest").GetProperty("codes").EnumerateArray()
            .Single(c => c.GetProperty("code").GetString() == "S").GetProperty("meaning").GetString());

        // citation.read, the citation's own read.
        var noCitations = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noCitations, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.CitationRead).ToArray());
        using var withoutRead = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noCitations));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await withoutRead.GetAsync("/api/v1/citations/nibrs/code-lists"), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task AnArrestsCodeLists_AreTheArresteeTables_AndNeedArrestReadNotIncidentOrCitationRead()
    {
        // A role that reads arrests but neither incidents nor citations: the arrest's lists are its own (classic
        // retirement B11, the React arrest's NIBRS section), the same tables as the citation's.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead && p != Permissions.CitationRead).ToArray());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/nibrs/code-lists")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/citations/nibrs/code-lists")).StatusCode);
        var lists = await JsonAsync(await officer.GetAsync("/api/v1/arrests/nibrs/code-lists"));

        var offenses = lists.GetProperty("arrestOffenses").EnumerateArray().Select(o => o.GetProperty("code").GetString()!).ToArray();
        Assert.Equal(NibrsOffenses.All.Where(o => !o.FederalOnly && o.Code != "09C").Select(o => o.Code), offenses);
        Assert.Equal(NibrsArrestTypes.All.Codes.Select(c => c.Code), Codes(lists.GetProperty("typeOfArrest")));
        Assert.Equal(NibrsCodes.ArresteeArmedWith.Codes.Select(c => c.Code), Codes(lists.GetProperty("armedWith")));
        Assert.Equal(NibrsAge.Codes.Codes.Select(c => c.Code).Where(c => !NibrsAge.VictimOnlyCodes.Contains(c)), Codes(lists.GetProperty("ageCodes")));

        // arrest.read, the arrest's own read.
        var noArrests = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noArrests, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.ArrestRead).ToArray());
        using var withoutRead = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noArrests));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await withoutRead.GetAsync("/api/v1/arrests/nibrs/code-lists"), HttpStatusCode.Forbidden)));
    }

    private static string[] Codes(JsonElement list) =>
        list.GetProperty("codes").EnumerateArray().Select(c => c.GetProperty("code").GetString()!).ToArray();

    private static string[] Strings(JsonElement element, string property) =>
        element.GetProperty(property).EnumerateArray().Select(v => v.GetString()!).ToArray();

    [Fact]
    public async Task AnAcceptance_IsRecordedAgainstTheReportShown_AndAStaleFingerprintIs409()
    {
        var recordsAccount = await host.CreateUserAsync(RoleNames.Records);
        using var records = await host.SignedInAsync(recordsAccount);
        var id = await ReportedIncidentAsync(records, recordsAccount);
        var shown = await FingerprintAsync(records, id);

        // The report changes after it was shown (the clearance takes no lock and is allowed on an open incident).
        Assert.Equal(HttpStatusCode.NoContent, (await records.PutAsync($"/api/v1/incidents/{id}/nibrs/clearance", Clearance())).StatusCode);
        var administrative = (await NibrsAsync(records, id)).GetProperty("administrative");
        Assert.Equal(("D", Yesterday), (administrative.GetProperty("exceptionalClearance").GetString(),
            administrative.GetProperty("exceptionalClearanceDate").GetString()));

        var stale = await Problem.ReadAsync(await AcceptAsync(records, id, shown), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));
        Assert.Equal(JsonValueKind.Null, (await ReportStatusAsync(records, id)).GetProperty("status").ValueKind);

        var current = await FingerprintAsync(records, id);
        Assert.NotEqual(shown, current);
        var accepted = await AcceptAsync(records, id, current, "DPS-0042");
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        Assert.Equal(0, accepted.Content.Headers.ContentLength ?? 0);

        var status = await ReportStatusAsync(records, id);
        Assert.Equal(("Accepted", Yesterday, "DPS-0042"), (status.GetProperty("status").GetString(),
            status.GetProperty("acceptedOn").GetString(), status.GetProperty("acceptedReference").GetString()));

        // Removing the clearance changes the report the state accepted: it is to be resubmitted.
        Assert.Equal(HttpStatusCode.NoContent,
            (await records.PostAsync($"/api/v1/incidents/{id}/nibrs/clearance/removal", new { reason = "Cleared in error." })).StatusCode);
        Assert.Equal("ChangedSinceAcceptance", (await ReportStatusAsync(records, id)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task AnAcceptanceThatIsRefused_OrNotReported_HasItsOwnAnswer()
    {
        var recordsAccount = await host.CreateUserAsync(RoleNames.Records);
        using var records = await host.SignedInAsync(recordsAccount);
        var id = await ReportedIncidentAsync(records, recordsAccount);
        var fingerprint = await FingerprintAsync(records, id);

        var invalid = await Problem.ReadAsync(await records.PostAsync($"/api/v1/incidents/{id}/nibrs/acceptance",
            new { acceptedOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3).ToString("yyyy-MM-dd"), reference = new string('9', 51) }),
            HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(invalid));
        var errors = invalid.GetProperty("errors");
        Assert.True(errors.TryGetProperty("ExpectedFingerprint", out _), errors.GetRawText());
        Assert.True(errors.TryGetProperty("AcceptedOn", out _), errors.GetRawText());
        Assert.True(errors.TryGetProperty("Reference", out _), errors.GetRawText());

        // A draft is not reported, so the state cannot have accepted it.
        var draft = await CreateIncidentAsync(records);
        var notReported = await Problem.ReadAsync(await AcceptAsync(records, draft, fingerprint), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("nibrs.report.not-reported", Problem.Code(notReported));

        // A deletion of a report the state never accepted is refused; the incident the route names is there.
        var never = await Problem.ReadAsync(await records.PostAsync($"/api/v1/incidents/{id}/nibrs/deletion", new { deletedOn = Yesterday }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("refused", Problem.Code(never));
    }

    [Fact]
    public async Task TheConfirmationNumber_LeavesNoClearCopyInTheAuditTrail()
    {
        // #369: the state's confirmation number is typed by a clerk with no format check, so the audit trail scrubs
        // it as typed text. One that holds an SSN or a phone number keeps neither in any audit row.
        const string ssn = "512-66-7393";
        const string phone = "214-555-0187";
        var reference = $"SSN {ssn} tel {phone}";
        var recordsAccount = await host.CreateUserAsync(RoleNames.Records);
        using var records = await host.SignedInAsync(recordsAccount);
        var id = await ReportedIncidentAsync(records, recordsAccount);
        var fingerprint = await FingerprintAsync(records, id);

        // A refused attempt (the reference too long) is recorded as well, with no criteria.
        var tooLong = await Problem.ReadAsync(await AcceptAsync(records, id, fingerprint, reference + new string('x', 40)), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(tooLong));
        Assert.DoesNotContain(ssn, tooLong.GetRawText());

        Assert.Equal(HttpStatusCode.NoContent, (await AcceptAsync(records, id, fingerprint, reference)).StatusCode);

        var rows = await host.AuditRowsForAsync(recordsAccount.UserId);
        Assert.Contains(rows, r => r.RequestName == nameof(RecordNibrsAcceptanceCommand) && r.Outcome == AuditOutcomes.Rejected);
        var accepted = Assert.Single(rows, r => r.RecordType == "NibrsReport" && r.ActionType == "Accepted");
        Assert.Equal(AuditSources.Api, accepted.Source);
        // Each run is its token under the host's identifier key (1.4 PR 5b), which the investigator's lookup finds.
        var lookup = host.Services.GetRequiredService<IAuditIdentifierTokenLookup>();
        var ssnToken = Assert.Single(await lookup.TokensForAsync(AuditIdentifier.SocialSecurityNumber, ssn, default));
        var phoneToken = Assert.Single(await lookup.TokensForAsync(AuditIdentifier.Phone, phone, default));
        Assert.Contains($"[SSN:{ssnToken}]", accepted.Message);
        Assert.Contains($"[PHONE:{phoneToken}]", accepted.Message);
        Assert.Contains($"[SSN:{ssnToken}]", accepted.Payload);
        Assert.All(rows, r =>
        {
            Assert.DoesNotContain(ssn, r.Message + r.Payload);
            Assert.DoesNotContain(phone, r.Message + r.Payload);
        });
        Assert.Equal(0, await host.AuditRowsContainingAsync(ssn));
        Assert.Equal(0, await host.AuditRowsContainingAsync(phone));

        // The record keeps what was typed, and shows it to those who may read the incident, as the page does.
        Assert.Equal(reference, (await ReportStatusAsync(records, id)).GetProperty("acceptedReference").GetString());
        // Neither the request nor the command prints it, should a log line quote one.
        Assert.DoesNotContain(ssn, new RecordNibrsAcceptanceRequest(fingerprint, DateOnly.FromDateTime(DateTime.UtcNow), reference).ToString());
        Assert.DoesNotContain(ssn, new RecordNibrsAcceptanceCommand(
            NibrsReportSourceKind.Incident, id, fingerprint, DateOnly.FromDateTime(DateTime.UtcNow), reference).ToString());
    }

    [Fact]
    public async Task TheSegmentAnswers_FollowTheIncidentsLockRules_AndTheClearanceTakesNoLock()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var id = await CreateIncidentAsync(holder);
        var nibrs = $"/api/v1/incidents/{id}/nibrs";

        // A draft nobody holds is answered without the lock, as on the page.
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PutAsync($"{nibrs}/cargo-theft", new { cargoTheft = true })).StatusCode);
        Assert.True((await NibrsAsync(holder, id)).GetProperty("administrative").GetProperty("cargoTheft").GetBoolean());

        // Past Draft, only under the caller's own lock.
        await host.SetIncidentStatusAsync(id, RecordStatus.Open);
        var noLock = await Problem.ReadAsync(await holder.PutAsync($"{nibrs}/cargo-theft", new { cargoTheft = false }), HttpStatusCode.Conflict);
        Assert.Equal("record.lock.required", Problem.Code(noLock));
        Assert.False(noLock.TryGetProperty("lockedBy", out _));
        Assert.Equal("record.lock.required", Problem.Code(await Problem.ReadAsync(
            await holder.PostAsync($"{nibrs}/texas/sexual-assault", Line()), HttpStatusCode.Conflict)));

        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PutAsync($"{nibrs}/cargo-theft", new { cargoTheft = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PutAsync($"{nibrs}/texas/family-violence", new { @override = false })).StatusCode);
        var view = await NibrsAsync(holder, id);
        Assert.False(view.GetProperty("administrative").GetProperty("cargoTheft").GetBoolean());
        Assert.False(view.GetProperty("texas").GetProperty("familyViolence").GetProperty("override").GetBoolean());

        // Someone else is refused while the holder edits, with the holder named; the clearance too, although it needs no
        // lock of its own, so it never interleaves with an edit in progress.
        foreach (var refused in new[]
                 {
                     await other.PutAsync($"{nibrs}/cargo-theft", new { cargoTheft = (bool?)null }),
                     await other.PutAsync($"{nibrs}/texas/family-violence", new { @override = true }),
                     await records.PutAsync($"{nibrs}/clearance", Clearance()),
                 })
        {
            var problem = await Problem.ReadAsync(refused, HttpStatusCode.Conflict);
            Assert.Contains(Problem.Code(problem), new[] { "record.locked", "record.lock.ownership" });
            Assert.Equal(holderAccount.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
            Assert.Equal(holderAccount.DisplayName, problem.GetProperty("lockedBy").GetProperty("displayName").GetString());
        }

        // Once it is released, the clearance goes through on the open incident without taking the lock.
        Assert.Equal(HttpStatusCode.NoContent, (await holder.DeleteAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await records.PutAsync($"{nibrs}/clearance", Clearance("B"))).StatusCode);
        Assert.Equal("B", (await NibrsAsync(records, id)).GetProperty("administrative").GetProperty("exceptionalClearance").GetString());
        Assert.False((await JsonAsync(await records.GetAsync($"/api/v1/incidents/{id}/lock"))).GetProperty("isLocked").GetBoolean());

        // Replacing a clearance needs a reason; removing one needs one too (the validators' 400).
        var noReason = await Problem.ReadAsync(await records.PostAsync($"{nibrs}/clearance/removal", new { }), HttpStatusCode.BadRequest);
        Assert.True(noReason.GetProperty("errors").TryGetProperty("Reason", out _), noReason.GetRawText());
        var badClearance = await Problem.ReadAsync(await records.PutAsync($"{nibrs}/clearance", new { code = "Z" }), HttpStatusCode.BadRequest);
        var fields = badClearance.GetProperty("errors");
        Assert.True(fields.TryGetProperty("Code", out _) && fields.TryGetProperty("Date", out _)
                    && fields.TryGetProperty("ConditionsConfirmed", out _) && fields.TryGetProperty("Reason", out _), fields.GetRawText());
    }

    [Fact]
    public async Task TheTexasSegments_AreWrittenInATexasAgency()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateIncidentAsync(officer);
        var lines = $"/api/v1/incidents/{id}/nibrs/texas/sexual-assault";

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync($"/api/v1/incidents/{id}/nibrs/texas/family-violence", new { @override = true })).StatusCode);
        Assert.True((await NibrsAsync(officer, id)).GetProperty("texas").GetProperty("familyViolence").GetProperty("override").GetBoolean());

        var added = await officer.PostAsync(lines, Line(1, 1, "01"));
        var lineId = (await JsonAsync(added, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal($"{lines}/{lineId}", added.Headers.Location?.OriginalString);
        var line = Assert.Single((await NibrsAsync(officer, id)).GetProperty("texas").GetProperty("sexualAssault").EnumerateArray());
        Assert.Equal(lineId, line.GetProperty("id").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync($"{lines}/{lineId}", Line(1, 1, "01", "02"))).StatusCode);
        line = Assert.Single((await NibrsAsync(officer, id)).GetProperty("texas").GetProperty("sexualAssault").EnumerateArray());
        Assert.Equal(new[] { "01", "02" }, line.GetProperty("line").GetProperty("codes").EnumerateArray().Select(c => c.GetString()));

        Assert.Equal("nibrs.texas.duplicate-line",
            Problem.Code(await Problem.ReadAsync(await officer.PostAsync(lines, Line(1, 1, "04")), HttpStatusCode.UnprocessableEntity)));
        var invalid = await Problem.ReadAsync(await officer.PostAsync(lines, new { victimSequenceNumber = 0, offenderSequenceNumber = 1 }), HttpStatusCode.BadRequest);
        Assert.True(invalid.GetProperty("errors").TryGetProperty("Line.Codes", out _), invalid.GetRawText());
        Assert.True(invalid.GetProperty("errors").TryGetProperty("Line.VictimSequenceNumber", out _), invalid.GetRawText());

        // A line the route names that is not on this incident is not found, as a child under its parent is.
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await officer.PutAsync($"{lines}/{Guid.NewGuid()}", Line()), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await officer.DeleteAsync($"{lines}/{Guid.NewGuid()}"), HttpStatusCode.NotFound)));
        var otherIncident = await CreateIncidentAsync(officer);
        Assert.Equal(HttpStatusCode.NotFound,
            (await officer.DeleteAsync($"/api/v1/incidents/{otherIncident}/nibrs/texas/sexual-assault/{lineId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{lines}/{lineId}")).StatusCode);
        Assert.Empty((await NibrsAsync(officer, id)).GetProperty("texas").GetProperty("sexualAssault").EnumerateArray());
    }

    /// <summary>A Texas drug seizure (DPS Segment 8, roadmap 1.10N PR 5a) the validator passes.</summary>
    private static object DrugSeizure() => new
    {
        marijuanaFieldType = 4, marijuanaFieldCount = 2, p2pLabs = 5,
        precursors = new[] { new { quantity = 12, measurement = "LB" }, new { quantity = 500, measurement = "GM" } },
    };

    [Fact]
    public async Task TheTexasDrugSeizure_IsWrittenAndShown_AndWhatSegment8CannotHoldIsAFieldError()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateIncidentAsync(officer);
        var route = $"/api/v1/incidents/{id}/nibrs/texas/drug-seizure";

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(route, DrugSeizure())).StatusCode);
        var view = await NibrsAsync(officer, id);
        var seizure = view.GetProperty("texas").GetProperty("drugSeizure");
        Assert.Equal((4, 2, 5), (seizure.GetProperty("marijuanaFieldType").GetInt32(), seizure.GetProperty("marijuanaFieldCount").GetInt32(),
            seizure.GetProperty("p2pLabs").GetInt32()));
        Assert.Equal(JsonValueKind.Null, seizure.GetProperty("methamphetamineLabs").ValueKind);
        // In the order of DPS's T9 list, whatever order they were sent in.
        Assert.Equal([("GM", 500), ("LB", 12)], seizure.GetProperty("precursors").EnumerateArray()
            .Select(p => (p.GetProperty("measurement").GetString(), p.GetProperty("quantity").GetInt32())));
        // No seized drug, so no overflow; the property part says so for a reader who may see it.
        Assert.Empty(view.GetProperty("property").GetProperty("drugPriority").GetProperty("texasOverflow").EnumerateArray());

        var invalid = await Problem.ReadAsync(await officer.PutAsync(route, new
        {
            marijuanaFieldType = 4, pcpLabs = 10,
            precursors = new[] { new { quantity = 0, measurement = "GM" }, new { quantity = 5, measurement = "DU" } },
        }), HttpStatusCode.BadRequest);
        var errors = invalid.GetProperty("errors");
        foreach (var field in new[] { "Seizure.MarijuanaFieldCount", "Seizure.PcpLabs", "Seizure.Precursors[0].Quantity", "Seizure.Precursors[1].Measurement" })
            Assert.True(errors.TryGetProperty(field, out _), field + ": " + invalid.GetRawText());

        // Nothing entered clears it.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(route, new { precursors = Array.Empty<object>() })).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await NibrsAsync(officer, id)).GetProperty("texas").GetProperty("drugSeizure").ValueKind);
    }

    [Fact]
    public async Task TheTexasRoutes_AreNotFound_ForAnAgencyOutsideTexas()
    {
        var oklahoma = Guid.NewGuid();
        await host.SetAgencySettingAsync(oklahoma, ConfigurationKeys.AgencyState, "OK");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, oklahoma));
        var id = await CreateIncidentAsync(officer);
        var texas = $"/api/v1/incidents/{id}/nibrs/texas";

        foreach (var response in new[]
                 {
                     await officer.PutAsync($"{texas}/family-violence", new { @override = true }),
                     await officer.PutAsync($"{texas}/drug-seizure", DrugSeizure()),
                     await officer.PostAsync($"{texas}/sexual-assault", Line()),
                     await officer.PutAsync($"{texas}/sexual-assault/{Guid.NewGuid()}", Line()),
                     await officer.DeleteAsync($"{texas}/sexual-assault/{Guid.NewGuid()}"),
                 })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal(TexasNibrsAvailability.UnavailableCode, Problem.Code(problem));
        }

        // The view has no Texas part, and the incident's own answers are still written.
        var view = await NibrsAsync(officer, id);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("texas").ValueKind);
        Assert.Equal("OK", view.GetProperty("administrative").GetProperty("stateCode").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync($"/api/v1/incidents/{id}/nibrs/cargo-theft", new { cargoTheft = true })).StatusCode);
    }

    [Fact]
    public async Task EveryRoute_Is401WithoutASession_AndEveryUnsafeOneNeedsTheAntiforgeryToken()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateIncidentAsync(officer);
        using var anonymous = host.NewClient();
        var arrest = await CreateArrestAsync(officer);
        var citation = await CreateCitationAsync(officer);
        var all = Routes(id).Append((HttpMethod.Get, "/api/v1/nibrs/queue", null)).Append((HttpMethod.Get, "/api/v1/nibrs/code-lists", null))
            .Append((HttpMethod.Post, "/api/v1/nibrs/reports/recheck", null))
            .Concat(ArresteeRoutes("arrests", arrest, id)).Concat(ArresteeRoutes("citations", citation, id)).ToList();

        foreach (var (method, url, body) in all)
        {
            var response = await anonymous.SendAsync(method, url, body, withToken: false);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {url}: {(int)response.StatusCode}");
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Unauthorized)));
        }

        foreach (var (method, url, body) in all.Where(r => r.Method != HttpMethod.Get))
        {
            var response = await officer.SendAsync(method, url, body, withToken: false);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{method} {url}: {(int)response.StatusCode}");
            Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
        }

        // Nothing was written without the token.
        var view = await NibrsAsync(officer, id);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("administrative").GetProperty("cargoTheft").ValueKind);
        Assert.Empty(view.GetProperty("texas").GetProperty("sexualAssault").EnumerateArray());
        Assert.Empty(view.GetProperty("offenses").EnumerateArray());
        Assert.Empty(view.GetProperty("victims").EnumerateArray());
        Assert.Empty(view.GetProperty("offenders").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, (await ArresteeAsync(officer, "arrests", arrest)).GetProperty("details").GetProperty("sex").ValueKind);
    }

    [Fact]
    public async Task AnotherAgencysIncident_IsNotFoundOnEveryRoute()
    {
        var theirsAccount = await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB);
        using var theirs = await host.SignedInAsync(theirsAccount);
        var description = $"Agency B robbery {Guid.NewGuid():N}";
        var id = await ReportedIncidentAsync(theirs, theirsAccount, description);
        Assert.Equal(HttpStatusCode.NoContent, (await AcceptAsync(theirs, id, await FingerprintAsync(theirs, id))).StatusCode);
        using var mine = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));

        foreach (var (method, url, body) in Routes(id))
        {
            var response = await mine.SendAsync(method, url, body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {url}: {(int)response.StatusCode} {text}");
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
            Assert.DoesNotContain(description, text);
        }

        var theirArrest = await CreateArrestAsync(theirs, incidentId: id);
        var theirCitation = await CreateCitationAsync(theirs);
        foreach (var (method, url, body) in ArresteeRoutes("arrests", theirArrest, id).Concat(ArresteeRoutes("citations", theirCitation, id)))
        {
            var response = await mine.SendAsync(method, url, body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {url}: {(int)response.StatusCode} {text}");
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
        }
        Assert.Equal(JsonValueKind.Null, (await ArresteeAsync(theirs, "arrests", theirArrest)).GetProperty("details").GetProperty("sex").ValueKind);

        // Their report is not in this agency's queue, and nothing of theirs changed.
        Assert.DoesNotContain(Items(await JsonAsync(await mine.GetAsync("/api/v1/nibrs/queue"))), i => i.GetProperty("sourceId").GetGuid() == id);
        var status = await ReportStatusAsync(theirs, id);
        Assert.Equal("Accepted", status.GetProperty("status").GetString());
        var theirView = await NibrsAsync(theirs, id);
        Assert.Equal(JsonValueKind.Null, theirView.GetProperty("administrative").GetProperty("cargoTheft").ValueKind);
        Assert.Single(theirView.GetProperty("offenses").EnumerateArray());
        Assert.Empty(theirView.GetProperty("victims").EnumerateArray());
        Assert.Empty(theirView.GetProperty("offenders").EnumerateArray());
    }

    [Fact]
    public async Task ARoleWithoutTheRequestsPermission_IsRefused()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateIncidentAsync(supervisor);
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var routes = Routes(id).ToList();

        // incident.write: the segments and the segment answers. A dispatcher reads incidents but does not write them.
        foreach (var (method, url, body) in routes.Where(r => r.Url.Contains("/cargo-theft") || r.Url.Contains("/texas/")).Concat(SegmentRoutes(id)))
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await dispatcher.SendAsync(method, url, body), HttpStatusCode.Forbidden)));

        // arrest.write and citation.write: the arrestee details and the link flag; nibrs.report: acceptance and deletion.
        var arrest = await CreateArrestAsync(supervisor, incidentId: id);
        var citation = await CreateCitationAsync(supervisor);
        foreach (var (method, url, body) in ArresteeRoutes("arrests", arrest, id).Concat(ArresteeRoutes("citations", citation, id)))
        {
            if (method == HttpMethod.Get)
                continue;
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await dispatcher.SendAsync(method, url, body), HttpStatusCode.Forbidden)));
            if (url.EndsWith("/acceptance") || url.EndsWith("/deletion"))
                Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.SendAsync(method, url, body), HttpStatusCode.Forbidden)));
        }

        // incident.clear and nibrs.report: an officer writes incidents but holds neither.
        foreach (var (method, url, body) in routes.Where(r => r.Url.Contains("/clearance") || r.Url.EndsWith("/acceptance") || r.Url.EndsWith("/deletion")))
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.SendAsync(method, url, body), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.GetAsync("/api/v1/nibrs/queue"), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.PostAsync("/api/v1/nibrs/reports/recheck"), HttpStatusCode.Forbidden)));

        // incident.read: every default role holds it, so an agency's edited role is needed to take it away.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Dispatcher,
            RolePermissions.For(RoleNames.Dispatcher).Where(p => p != Permissions.IncidentRead).ToArray());
        using var withoutRead = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await withoutRead.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.Forbidden)));

        // arrest.read and citation.read: the arrest's and the citation's reports.
        var withoutRecords = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(withoutRecords, RoleNames.Dispatcher,
            RolePermissions.For(RoleNames.Dispatcher).Where(p => p != Permissions.ArrestRead && p != Permissions.CitationRead).ToArray());
        using var theirSupervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, withoutRecords));
        using var withoutArrestRead = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, withoutRecords));
        foreach (var (record, recordId) in new[] { ("arrests", await CreateArrestAsync(theirSupervisor)), ("citations", await CreateCitationAsync(theirSupervisor)) })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
                await withoutArrestRead.GetAsync($"/api/v1/{record}/{recordId}/nibrs"), HttpStatusCode.Forbidden)));
        }

        // Nothing was written.
        var view = await NibrsAsync(supervisor, id);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("administrative").GetProperty("cargoTheft").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("administrative").GetProperty("exceptionalClearance").ValueKind);
        Assert.Empty(view.GetProperty("offenses").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, (await ArresteeAsync(supervisor, "arrests", arrest)).GetProperty("details").GetProperty("sex").ValueKind);
    }

    [Fact]
    public async Task TheView_NamesTheLinkedPerson_OnlyToAReaderOfTheNameIndex()
    {
        // An agency whose Dispatcher role reads incidents but not names (its role from before the default role set, 1.3 PR 6,
        // which read incidents).
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Dispatcher,
            RolePermissions.Legacy(RoleNames.Dispatcher).Where(p => p != Permissions.NameRead).ToArray());
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        using var withoutNames = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency));

        var created = await supervisor.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = "Quill", firstName = "Ada" });
        var nameId = (await JsonAsync(created, HttpStatusCode.Created)).GetProperty("name").GetProperty("id").GetGuid();
        var id = await CreateCompleteIncidentAsync(supervisor, "Robbery of a named victim");
        await host.SendAsAsync(supervisorAccount, new SaveIncidentOffenseCommand(id, null, "120", Robbery));
        await host.SendAsAsync(supervisorAccount, new SaveIncidentVictimCommand(id, null, new IncidentVictimDetails
        {
            VictimType = "I", NameId = nameId, OffenseCodes = ["120"],
        }));

        var named = Assert.Single((await NibrsAsync(supervisor, id)).GetProperty("victims").EnumerateArray());
        Assert.Equal("Quill, Ada", named.GetProperty("nameDisplay").GetString());
        Assert.Equal(JsonValueKind.Number, named.GetProperty("nameRecordNumber").ValueKind);

        var unnamed = Assert.Single((await NibrsAsync(withoutNames, id)).GetProperty("victims").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, unnamed.GetProperty("nameDisplay").ValueKind);
        Assert.Equal(JsonValueKind.Null, unnamed.GetProperty("nameRecordNumber").ValueKind);
    }

    [Fact]
    public async Task TheQueue_FiltersByStatus_Pages_AndLeavesOutReportsTheReaderMayNotRead()
    {
        // An agency whose Records role holds nibrs.report but not arrest.read.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records,
            RolePermissions.For(RoleNames.Records).Where(p => p != Permissions.ArrestRead).ToArray());
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        using var recordsWithoutArrests = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));

        // Changed since acceptance: an incident whose clearance changed after the state accepted it.
        var changed = await ReportedIncidentAsync(supervisor, supervisorAccount, "Robbery, cleared later");
        Assert.Equal(HttpStatusCode.NoContent, (await AcceptAsync(supervisor, changed, await FingerprintAsync(supervisor, changed))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/incidents/{changed}/nibrs/clearance", Clearance())).StatusCode);

        // Deletion needed: an incident voided after the state accepted it.
        var voided = await ReportedIncidentAsync(supervisor, supervisorAccount, "Robbery, entered in error");
        Assert.Equal(HttpStatusCode.NoContent, (await AcceptAsync(supervisor, voided, await FingerprintAsync(supervisor, voided))).StatusCode);
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{voided}/void", new { reason = "Entered in error" }));

        // A Group B arrest report (disorderly conduct, 90C) accepted, then changed.
        var arrest = await GroupBArrestAsync(supervisor, supervisorAccount);
        var shown = (await host.SendAsAsync(supervisorAccount, new GetArrestNibrsQuery(arrest))).ReportStatus!;
        await host.SendAsAsync(supervisorAccount, new RecordNibrsAcceptanceCommand(
            NibrsReportSourceKind.Arrest, arrest, shown.CurrentFingerprint!, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1), null));
        await host.SendAsAsync(supervisorAccount, new UpdateArrestNibrsCommand(arrest, DisorderlyConduct("37")));

        var all = await JsonAsync(await supervisor.GetAsync("/api/v1/nibrs/queue"));
        Assert.Equal(3, all.GetProperty("totalCount").GetInt32());
        Assert.Equal(
            new (string?, string?)[] { ("Arrest", "ChangedSinceAcceptance"), ("Incident", "ChangedSinceAcceptance"), ("Incident", "DeletionNeeded") },
            Items(all).Select(i => (i.GetProperty("sourceKind").GetString(), i.GetProperty("status").GetString())).Order());
        Assert.Equal("GroupBArrest", Items(all).Single(i => i.GetProperty("sourceId").GetGuid() == arrest).GetProperty("reportType").GetString());

        var deletion = await JsonAsync(await supervisor.GetAsync("/api/v1/nibrs/queue?status=DeletionNeeded"));
        Assert.Equal(voided, Assert.Single(Items(deletion)).GetProperty("sourceId").GetGuid());
        var resubmit = await JsonAsync(await supervisor.GetAsync("/api/v1/nibrs/queue?status=ChangedSinceAcceptance"));
        Assert.Equal(2, resubmit.GetProperty("totalCount").GetInt32());

        // Paged: one a page, the second page holds the other one.
        var first = await JsonAsync(await supervisor.GetAsync("/api/v1/nibrs/queue?status=ChangedSinceAcceptance&page=1&pageSize=1"));
        var second = await JsonAsync(await supervisor.GetAsync("/api/v1/nibrs/queue?status=ChangedSinceAcceptance&page=2&pageSize=1"));
        Assert.Equal((2, 2, 1), (second.GetProperty("totalCount").GetInt32(), second.GetProperty("pageNumber").GetInt32(), second.GetProperty("pageSize").GetInt32()));
        Assert.NotEqual(Assert.Single(Items(first)).GetProperty("sourceId").GetGuid(), Assert.Single(Items(second)).GetProperty("sourceId").GetGuid());

        // Only the two work statuses, and no more than the largest page.
        var accepted = await Problem.ReadAsync(await supervisor.GetAsync("/api/v1/nibrs/queue?status=Accepted"), HttpStatusCode.BadRequest);
        Assert.True(accepted.GetProperty("errors").TryGetProperty("Status", out _), accepted.GetRawText());
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await supervisor.GetAsync($"/api/v1/nibrs/queue?pageSize={Modules.Records.Application.Common.Paging.ListPaging.MaxPageSize + 1}"),
            HttpStatusCode.BadRequest)));

        // Without arrest.read the Group B report is neither listed nor counted.
        var withoutArrests = await JsonAsync(await recordsWithoutArrests.GetAsync("/api/v1/nibrs/queue"));
        Assert.Equal(2, withoutArrests.GetProperty("totalCount").GetInt32());
        Assert.All(Items(withoutArrests), i => Assert.Equal("Incident", i.GetProperty("sourceKind").GetString()));

        // Recording the voided incident's deletion takes it out of the queue; recording it twice is refused.
        var deleted = await supervisor.PostAsync($"/api/v1/incidents/{voided}/nibrs/deletion", new { deletedOn = Yesterday });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0, (await JsonAsync(await supervisor.GetAsync("/api/v1/nibrs/queue?status=DeletionNeeded"))).GetProperty("totalCount").GetInt32());
        Assert.Equal("Deleted", (await ReportStatusAsync(supervisor, voided)).GetProperty("status").GetString());
        await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/incidents/{voided}/nibrs/deletion", new { deletedOn = Yesterday }),
            HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task TheRoutes_AreInTheOpenApiDocument_WithTheEnumerationsAsStrings()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var document = await JsonAsync(await client.GetAsync("/api/v1/openapi.json"));
        var paths = document.GetProperty("paths");

        foreach (var (path, methods) in new[]
                 {
                     ("/api/v1/incidents/{id}/nibrs", new[] { "get" }),
                     ("/api/v1/incidents/{id}/nibrs/cargo-theft", ["put"]),
                     ("/api/v1/incidents/{id}/nibrs/clearance", ["put"]),
                     ("/api/v1/incidents/{id}/nibrs/clearance/removal", ["post"]),
                     ("/api/v1/incidents/{id}/nibrs/texas/family-violence", ["put"]),
                     ("/api/v1/incidents/{id}/nibrs/texas/sexual-assault", ["post"]),
                     ("/api/v1/incidents/{id}/nibrs/texas/sexual-assault/{lineId}", ["put", "delete"]),
                     ("/api/v1/incidents/{id}/nibrs/acceptance", ["post"]),
                     ("/api/v1/incidents/{id}/nibrs/deletion", ["post"]),
                     ("/api/v1/incidents/{id}/nibrs/offenses", ["post"]),
                     ("/api/v1/incidents/{id}/nibrs/offenses/from-charges", ["post"]),
                     ("/api/v1/incidents/{id}/nibrs/offenses/{offenseId}", ["put", "delete"]),
                     ("/api/v1/incidents/{id}/nibrs/victims", ["post"]),
                     ("/api/v1/incidents/{id}/nibrs/victims/{victimId}", ["put", "delete"]),
                     ("/api/v1/incidents/{id}/nibrs/offenders", ["post"]),
                     ("/api/v1/incidents/{id}/nibrs/offenders/unknown", ["post"]),
                     ("/api/v1/incidents/{id}/nibrs/offenders/{offenderId}", ["put", "delete"]),
                     ("/api/v1/arrests/{id}/nibrs", ["get", "put"]),
                     ("/api/v1/arrests/{id}/nibrs/links/{incidentId}", ["put"]),
                     ("/api/v1/arrests/{id}/nibrs/acceptance", ["post"]),
                     ("/api/v1/arrests/{id}/nibrs/deletion", ["post"]),
                     ("/api/v1/citations/{id}/nibrs", ["get", "put"]),
                     ("/api/v1/citations/{id}/nibrs/links/{incidentId}", ["put"]),
                     ("/api/v1/citations/{id}/nibrs/acceptance", ["post"]),
                     ("/api/v1/citations/{id}/nibrs/deletion", ["post"]),
                     ("/api/v1/nibrs/queue", ["get"]),
                     ("/api/v1/nibrs/code-lists", ["get"]),
                     ("/api/v1/incidents/{id}/nibrs/offenses/{offenseId}/property-loss", ["put"]),
                     ("/api/v1/incidents/{id}/nibrs/drug-priority", ["put"]),
                     ("/api/v1/nibrs/reports/recheck", ["post"]),
                 })
        {
            Assert.True(paths.TryGetProperty(path, out var item), path);
            foreach (var method in methods)
                Assert.True(item.TryGetProperty(method, out _), $"{method} {path}");
        }

        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.Equal(new[] { "Accepted", "ChangedSinceAcceptance", "DeletionNeeded", "Deleted" },
            schemas.GetProperty(nameof(NibrsReportStatus)).GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        // No example carries a confirmation number.
        Assert.DoesNotContain("\"example\"", schemas.GetProperty(nameof(RecordNibrsAcceptanceRequest)).GetRawText());
    }

    private static async Task<JsonElement> ArresteeAsync(ApiClient client, string record, Guid id) =>
        await JsonAsync(await client.GetAsync($"/api/v1/{record}/{id}/nibrs"));

    private static async Task<Guid> CreatedIdAsync(HttpResponseMessage response, string location)
    {
        var created = await JsonAsync(response, HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal($"{location}/{id}", response.Headers.Location?.OriginalString);
        return id;
    }

    [Fact]
    public async Task TheSegments_AreAddedChangedAndRemoved_AndAChildNotOnTheIncidentIs404()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateIncidentAsync(officer, "Robbery with a known offender");
        var nibrs = $"/api/v1/incidents/{id}/nibrs";

        // A draft nobody holds is written without the lock, as on the page.
        var offense = await CreatedIdAsync(await officer.PostAsync($"{nibrs}/offenses", new { offenseCode = "120", details = Robbery }), $"/api/v1/incidents/{id}/nibrs/offenses");
        var offender = await CreatedIdAsync(await officer.PostAsync($"{nibrs}/offenders", new { age = "30", sex = "M", race = "W" }), $"/api/v1/incidents/{id}/nibrs/offenders");
        var victim = await CreatedIdAsync(await officer.PostAsync($"{nibrs}/victims", new
        {
            victimType = "I", offenseCodes = new[] { "120" }, age = "41", sex = "F", race = "B", injuries = new[] { "N" },
            relationships = new[] { new { offenderSequenceNumber = 1, code = "ST" } },
        }), $"/api/v1/incidents/{id}/nibrs/victims");

        var view = await NibrsAsync(officer, id);
        Assert.Equal(offense, Assert.Single(view.GetProperty("offenses").EnumerateArray()).GetProperty("id").GetGuid());
        var shownVictim = Assert.Single(view.GetProperty("victims").EnumerateArray());
        Assert.Equal(victim, shownVictim.GetProperty("id").GetGuid());
        Assert.Equal("ST", Assert.Single(shownVictim.GetProperty("details").GetProperty("relationships").EnumerateArray()).GetProperty("code").GetString());
        Assert.Equal(offender, Assert.Single(view.GetProperty("offenders").EnumerateArray()).GetProperty("id").GetGuid());

        // Replaced in full: the offense attempted, the victim's age, the offender's.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync($"{nibrs}/offenses/{offense}",
            new { offenseCode = "120", details = Robbery with { AttemptedCompleted = "A" } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync($"{nibrs}/victims/{victim}", new
        {
            details = new { victimType = "I", offenseCodes = new[] { "120" }, age = "42", sex = "F", race = "B", injuries = new[] { "N" },
                relationships = new[] { new { offenderSequenceNumber = 1, code = "AQ" } } },
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync($"{nibrs}/offenders/{offender}", new { details = new { age = "31" } })).StatusCode);
        view = await NibrsAsync(officer, id);
        Assert.Equal("A", view.GetProperty("offenses")[0].GetProperty("details").GetProperty("attemptedCompleted").GetString());
        Assert.Equal("42", view.GetProperty("victims")[0].GetProperty("details").GetProperty("age").GetString());
        Assert.Equal("AQ", view.GetProperty("victims")[0].GetProperty("details").GetProperty("relationships")[0].GetProperty("code").GetString());
        Assert.Equal("31", view.GetProperty("offenders")[0].GetProperty("details").GetProperty("age").GetString());

        // The domain's refusals: offender 00 beside a numbered one, a victim of an offense not on the incident.
        Assert.Equal("nibrs.offender.unknown-with-others", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"{nibrs}/offenders/unknown"), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("nibrs.victim.offense-missing", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"{nibrs}/victims", new { victimType = "I", offenseCodes = new[] { "13A" } }), HttpStatusCode.UnprocessableEntity)));
        // The validators' 400: no offense code, no details, no type of victim.
        var noCode = await Problem.ReadAsync(await officer.PostAsync($"{nibrs}/offenses", new { }), HttpStatusCode.BadRequest);
        Assert.True(noCode.GetProperty("errors").TryGetProperty("OffenseCode", out _), noCode.GetRawText());
        Assert.True(noCode.GetProperty("errors").TryGetProperty("Details", out _), noCode.GetRawText());
        var noType = await Problem.ReadAsync(await officer.PutAsync($"{nibrs}/victims/{victim}", new { details = new { } }), HttpStatusCode.BadRequest);
        Assert.True(noType.GetProperty("errors").TryGetProperty("Details.VictimType", out _), noType.GetRawText());

        // An empty list entry, which the page never sends, is a 400 too, not a server error.
        foreach (var (url, body) in new (string, object)[]
                 {
                     ($"{nibrs}/victims", new { victimType = "I", offenseCodes = new string?[] { null } }),
                     ($"{nibrs}/victims", new { victimType = "I", offenseCodes = new[] { "120" }, relationships = new object?[] { null } }),
                     ($"{nibrs}/victims", new { victimType = "I", offenseCodes = new[] { "120" }, relationships = new[] { new { offenderSequenceNumber = 1, code = (string?)null } } }),
                     ($"{nibrs}/offenses", new { offenseCode = "13A", details = new { weapons = new object?[] { null } } }),
                 })
        {
            Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await officer.PostAsync(url, body), HttpStatusCode.BadRequest)));
        }

        // A child the route names that is not on the incident is a 404, the empty id included (the saves read it as "add").
        foreach (var (method, url, body) in SegmentRoutes(id).Where(r => r.Method != HttpMethod.Post && !r.Url.EndsWith("/drug-priority"))
                     .Concat(new (HttpMethod, string, object?)[]
                     {
                         (HttpMethod.Put, $"{nibrs}/offenses/{Guid.Empty}", new { offenseCode = "120", details = Robbery }),
                         (HttpMethod.Put, $"{nibrs}/victims/{Guid.Empty}", new { details = new { victimType = "B" } }),
                         (HttpMethod.Delete, $"{nibrs}/offenders/{Guid.Empty}", null),
                     }))
        {
            var response = await officer.SendAsync(method, url, body);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
        }
        view = await NibrsAsync(officer, id);
        Assert.Equal((1, 1, 1), (view.GetProperty("offenses").GetArrayLength(), view.GetProperty("victims").GetArrayLength(), view.GetProperty("offenders").GetArrayLength()));

        // Removed: the offender (and the victim's relationship to them), the victim, the offense; then offender 00.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{nibrs}/offenders/{offender}")).StatusCode);
        Assert.Empty((await NibrsAsync(officer, id)).GetProperty("victims")[0].GetProperty("details").GetProperty("relationships").EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{nibrs}/victims/{victim}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{nibrs}/offenses/{offense}")).StatusCode);
        var unknown = await CreatedIdAsync(await officer.PostAsync($"{nibrs}/offenders/unknown"), $"/api/v1/incidents/{id}/nibrs/offenders");
        view = await NibrsAsync(officer, id);
        Assert.Empty(view.GetProperty("offenses").EnumerateArray());
        Assert.Empty(view.GetProperty("victims").EnumerateArray());
        var zero = Assert.Single(view.GetProperty("offenders").EnumerateArray());
        Assert.Equal(unknown, zero.GetProperty("id").GetGuid());
        Assert.True(zero.GetProperty("isUnknown").GetBoolean());

        // No linked charge maps to a Group A code: nothing is added, and the answer says so.
        var added = await JsonAsync(await officer.PostAsync($"{nibrs}/offenses/from-charges"));
        Assert.Empty(added.GetProperty("added").EnumerateArray());
    }

    [Fact]
    public async Task TheSegments_FollowTheIncidentsLockRules()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateIncidentAsync(holder);
        var nibrs = $"/api/v1/incidents/{id}/nibrs";
        var offense = await CreatedIdAsync(await holder.PostAsync($"{nibrs}/offenses", new { offenseCode = "120", details = Robbery }), $"{nibrs}/offenses");
        await host.SetIncidentStatusAsync(id, RecordStatus.Open);

        // Past Draft, only under the caller's own lock, which is checked before the route's child is looked up. (Adding
        // offenses from charges writes nothing here, as no linked charge maps to a code, so it is not refused.)
        foreach (var (method, url, body) in SegmentRoutes(id).Where(r => !r.Url.EndsWith("/from-charges"))
                     .Append((HttpMethod.Put, $"{nibrs}/offenses/{offense}", new { offenseCode = "120", details = Robbery })))
        {
            var response = await holder.SendAsync(method, url, body);
            var problem = await Problem.ReadAsync(response, HttpStatusCode.Conflict);
            Assert.True(Problem.Code(problem) == "record.lock.required", $"{method} {url}: {Problem.Code(problem)}");
        }

        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PutAsync($"{nibrs}/offenses/{offense}",
            new { offenseCode = "120", details = Robbery with { AttemptedCompleted = "A" } })).StatusCode);
        await CreatedIdAsync(await holder.PostAsync($"{nibrs}/offenders/unknown"), $"{nibrs}/offenders");

        // Someone else is refused while the holder edits, with the holder named.
        var refused = await Problem.ReadAsync(await other.PostAsync($"{nibrs}/victims", new { victimType = "B", offenseCodes = new[] { "120" } }),
            HttpStatusCode.Conflict);
        Assert.Contains(Problem.Code(refused), new[] { "record.locked", "record.lock.ownership" });
        Assert.Equal(holderAccount.UserId, refused.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.Empty((await NibrsAsync(holder, id)).GetProperty("victims").EnumerateArray());
    }

    [Fact]
    public async Task LinkingAVictimOrOffenderToAName_NeedsNameRead()
    {
        // An agency whose Officer role writes incidents but does not read names.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.NameRead).ToArray());
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var withoutNames = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var recordsAccount = await host.CreateUserAsync(RoleNames.Records, agency);

        // Born in 1985: 41 on the incident's date, 20 Nov 2026.
        var born = await JsonAsync(await supervisor.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = "Vance", firstName = "Iris", dateOfBirth = "1985-03-02" }), HttpStatusCode.Created);
        var nameId = born.GetProperty("name").GetProperty("id").GetGuid();
        var other = await CreatePersonAsync(supervisor, "Okafor");
        var id = await CreateCompleteIncidentAsync(supervisor, "Robbery of a named victim");
        var nibrs = $"/api/v1/incidents/{id}/nibrs";
        await CreatedIdAsync(await supervisor.PostAsync($"{nibrs}/offenses", new { offenseCode = "120", details = Robbery }), $"{nibrs}/offenses");

        // A reader of names links one, and the blank age is taken from the name record.
        var linked = await CreatedIdAsync(await supervisor.PostAsync($"{nibrs}/victims",
            new { victimType = "I", nameId, offenseCodes = new[] { "120" } }), $"{nibrs}/victims");
        Assert.Equal("41", (await NibrsAsync(supervisor, id)).GetProperty("victims")[0].GetProperty("details").GetProperty("age").GetString());

        // Without name.read a new link is refused as a name that does not exist is, for a victim and for an offender.
        foreach (var refusal in new[]
                 {
                     await withoutNames.PostAsync($"{nibrs}/victims", new { victimType = "I", nameId, offenseCodes = new[] { "120" } }),
                     await withoutNames.PostAsync($"{nibrs}/offenders", new { nameId }),
                     await withoutNames.PostAsync($"{nibrs}/offenders", new { nameId = Guid.NewGuid() }),
                 })
        {
            var problem = await Problem.ReadAsync(refusal, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("That name is not in the name index.", problem.GetProperty("detail").GetString());
        }

        // Moving the stored link to another name is refused too, for a victim and for an offender.
        var moved = await withoutNames.PutAsync($"{nibrs}/victims/{linked}",
            new { details = new { victimType = "I", nameId = other, offenseCodes = new[] { "120" } }, openedNameId = nameId });
        Assert.Equal("That name is not in the name index.", (await Problem.ReadAsync(moved, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString());
        var offender = await CreatedIdAsync(await supervisor.PostAsync($"{nibrs}/offenders", new { nameId = other }), $"{nibrs}/offenders");
        var movedOffender = await withoutNames.PutAsync($"{nibrs}/offenders/{offender}", new { details = new { nameId }, openedNameId = other });
        Assert.Equal("That name is not in the name index.",
            (await Problem.ReadAsync(movedOffender, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString());

        // A victim the route names that is not on the incident is a 404 whatever name the body carries.
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await withoutNames.PutAsync($"{nibrs}/victims/{Guid.NewGuid()}",
            new { details = new { victimType = "I", nameId = other, offenseCodes = new[] { "120" } } }), HttpStatusCode.NotFound)));

        // openedNameId other than the stored link: someone relinked the victim since the form was opened.
        var stale = await supervisor.PutAsync($"{nibrs}/victims/{linked}",
            new { details = new { victimType = "I", nameId, offenseCodes = new[] { "120" } }, openedNameId = other });
        Assert.Equal("nibrs.name.changed", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.UnprocessableEntity)));

        // Keeping it is allowed, but nothing is read from the name: a blanked age stays blank.
        Assert.Equal(HttpStatusCode.NoContent, (await withoutNames.PutAsync($"{nibrs}/victims/{linked}",
            new { details = new { victimType = "I", nameId, offenseCodes = new[] { "120" }, sex = "F" }, openedNameId = nameId })).StatusCode);
        var kept = (await NibrsAsync(supervisor, id)).GetProperty("victims")[0];
        Assert.Equal(nameId, kept.GetProperty("details").GetProperty("nameId").GetGuid());
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("details").GetProperty("age").ValueKind);
        Assert.Equal("F", kept.GetProperty("details").GetProperty("sex").GetString());
        Assert.Single((await NibrsAsync(supervisor, id)).GetProperty("victims").EnumerateArray());
        Assert.Equal(other, Assert.Single((await NibrsAsync(supervisor, id)).GetProperty("offenders").EnumerateArray())
            .GetProperty("details").GetProperty("nameId").GetGuid());

        // A form opened before a merge carries the retired name, which is the survivor now stored: not a new link.
        var survivor = await CreatePersonAsync(supervisor, "Vance-Survivor");
        await host.SendAsAsync(recordsAccount, new MergeNamesCommand(survivor, nameId, [], "Same person: fingerprints match"));
        Assert.Equal(survivor, (await NibrsAsync(supervisor, id)).GetProperty("victims")[0].GetProperty("details").GetProperty("nameId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await withoutNames.PutAsync($"{nibrs}/victims/{linked}",
            new { details = new { victimType = "I", nameId, offenseCodes = new[] { "120" }, sex = "F" }, openedNameId = nameId })).StatusCode);
        Assert.Equal(survivor, (await NibrsAsync(supervisor, id)).GetProperty("victims")[0].GetProperty("details").GetProperty("nameId").GetGuid());
        nameId = survivor;

        // A reader of names saving a blank age has it filled from the name; removing the link needs no name.read.
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"{nibrs}/victims/{linked}",
            new { details = new { victimType = "I", nameId, offenseCodes = new[] { "120" }, sex = "F" } })).StatusCode);
        Assert.Equal(survivor, (await NibrsAsync(supervisor, id)).GetProperty("victims")[0].GetProperty("details").GetProperty("nameId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await withoutNames.PutAsync($"{nibrs}/victims/{linked}",
            new { details = new { victimType = "I", offenseCodes = new[] { "120" }, age = "41", sex = "F" } })).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await NibrsAsync(supervisor, id)).GetProperty("victims")[0].GetProperty("details").GetProperty("nameId").ValueKind);
    }

    [Fact]
    public async Task AnOrganizationVictim_LinksABusinessName_AndEachKindIsRefusedTheOther()
    {
        // Roadmap 1.13 PR 6 (spec D17): B, F, G, R and O link an organization, I and L a person, S and U nothing.
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var store = (await JsonAsync(await officer.PostAsync("/api/v1/names",
                new { nameType = "Business", lastOrBusinessName = $"Corner Pharmacy {Guid.NewGuid():N}"[..25], organizationType = "Business" }),
            HttpStatusCode.Created)).GetProperty("name").GetProperty("id").GetGuid();
        var person = await CreatePersonAsync(officer, "Delgado");
        var id = await CreateCompleteIncidentAsync(officer, "Robbery at a pharmacy");
        var nibrs = $"/api/v1/incidents/{id}/nibrs";
        await CreatedIdAsync(await officer.PostAsync($"{nibrs}/offenses", new { offenseCode = "120", details = Robbery }), $"{nibrs}/offenses");

        // The business victim links the store; nothing is read from it into the segment.
        var victim = await CreatedIdAsync(await officer.PostAsync($"{nibrs}/victims",
            new { victimType = "B", nameId = store, offenseCodes = new[] { "120" } }), $"{nibrs}/victims");
        var details = Assert.Single((await NibrsAsync(officer, id)).GetProperty("victims").EnumerateArray()).GetProperty("details");
        Assert.Equal(store, details.GetProperty("nameId").GetGuid());
        foreach (var field in new[] { "age", "sex", "race", "ethnicity", "residentStatus" })
            Assert.Equal(JsonValueKind.Null, details.GetProperty(field).ValueKind);

        // Each kind refuses the other, and a society or unknown victim refuses any name.
        foreach (var (body, detail) in new (object Body, string Detail)[]
                 {
                     (new { victimType = "B", nameId = person, offenseCodes = new[] { "120" } },
                         "Only an organization can be linked to a business, financial institution, government, religious organization or other victim."),
                     (new { victimType = "I", nameId = store, offenseCodes = new[] { "120" } },
                         "Only a person can be linked to an individual or law enforcement officer victim."),
                     (new { victimType = "U", nameId = store, offenseCodes = new[] { "120" } },
                         "A society/public or unknown victim is not linked to a name."),
                 })
        {
            var problem = await Problem.ReadAsync(await officer.PostAsync($"{nibrs}/victims", body), HttpStatusCode.UnprocessableEntity);
            Assert.Equal(detail, problem.GetProperty("detail").GetString());
        }

        // Changing the business victim to an individual while it keeps the store's link is refused the same way.
        var changed = await officer.PutAsync($"{nibrs}/victims/{victim}",
            new { details = new { victimType = "I", nameId = store, offenseCodes = new[] { "120" } }, openedNameId = store });
        Assert.Equal("Only a person can be linked to an individual or law enforcement officer victim.",
            (await Problem.ReadAsync(changed, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString());
        Assert.Single((await NibrsAsync(officer, id)).GetProperty("victims").EnumerateArray());

        // The store is on the report, and the report's people say what type of organization it is.
        var role = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "V", "Victim");
        var involvement = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/persons", new { nameId = store, roleId = role }),
            HttpStatusCode.Created)).GetProperty("involvementId").GetGuid();
        JsonElement StoreOnReport(JsonElement persons) =>
            persons.GetProperty("people").EnumerateArray().Single(p => p.GetProperty("involvementId").GetGuid() == involvement);
        Assert.Equal("Business", StoreOnReport(await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/persons")))
            .GetProperty("organizationType").GetString());
        // A reader of the report who may not read names is not told it.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Analyst,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.NameRead).ToArray());
        using var withoutNames = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));
        Assert.Equal(JsonValueKind.Null, StoreOnReport(await JsonAsync(await withoutNames.GetAsync($"/api/v1/incidents/{id}/persons")))
            .GetProperty("organizationType").ValueKind);

        // A records clerk moves the link to another organization, never to a person.
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var market = (await JsonAsync(await officer.PostAsync("/api/v1/names",
                new { nameType = "Business", lastOrBusinessName = $"Market {Guid.NewGuid():N}"[..20] }), HttpStatusCode.Created))
            .GetProperty("name").GetProperty("id").GetGuid();
        var toPerson = await records.PostAsync("/api/v1/names/relink",
            new { recordType = "IncidentVictim", recordId = victim, fromNameId = store, toNameId = person, reason = "The wrong store was chosen" });
        Assert.Equal("name.link.organization", Problem.Code(await Problem.ReadAsync(toPerson, HttpStatusCode.UnprocessableEntity)));
        await JsonAsync(await records.PostAsync("/api/v1/names/relink",
            new { recordType = "IncidentVictim", recordId = victim, fromNameId = store, toNameId = market, reason = "The wrong store was chosen" }));
        Assert.Equal(market, (await NibrsAsync(officer, id)).GetProperty("victims")[0].GetProperty("details").GetProperty("nameId").GetGuid());

        // While the victim links it, the market (no organization type to clear first) cannot be made a person: the refusal
        // names the incident.
        var number = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("details").GetProperty("incidentNum").GetString()!;
        var made = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/names/{market}",
            new { nameType = "Person", lastOrBusinessName = "Market", firstName = "Corner" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("name.type.linked", Problem.Code(made));
        Assert.Contains(number, made.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task AnArrestsAndACitationsReport_AreReadAndWritten_UnderTheirOwnEditRules()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var incident = await CreateIncidentAsync(holder, "Disorderly conduct at a bar");
        var arrest = await CreateArrestAsync(holder, incidentId: incident);
        var citation = await CreateCitationAsync(holder);

        // Read: the arrest's own report and the citation's, the enumerations as strings.
        var shown = await ArresteeAsync(holder, "arrests", arrest);
        Assert.Equal("Arrest", shown.GetProperty("kind").GetString());
        Assert.Equal(arrest, shown.GetProperty("recordId").GetGuid());
        Assert.Equal(JsonValueKind.String, shown.GetProperty("reportKind").ValueKind);
        Assert.Equal("Citation", (await ArresteeAsync(holder, "citations", citation)).GetProperty("kind").GetString());

        // A draft is written without the lock.
        var details = new { typeOfArrest = "O", arrestOffenseCode = "90C", armedWith = new[] { new { code = "01" } }, age = "36", sex = "M", race = "W" };
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PutAsync($"/api/v1/arrests/{arrest}/nibrs", details)).StatusCode);
        var written = (await ArresteeAsync(holder, "arrests", arrest)).GetProperty("details");
        Assert.Equal(("O", "90C", "36"), (written.GetProperty("typeOfArrest").GetString(), written.GetProperty("arrestOffenseCode").GetString(), written.GetProperty("age").GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PutAsync($"/api/v1/citations/{citation}/nibrs", new { arrestOffenseCode = "90C", age = "36", sex = "M" })).StatusCode);
        Assert.Equal("90C", (await ArresteeAsync(holder, "citations", citation)).GetProperty("details").GetProperty("arrestOffenseCode").GetString());

        // What the FBI could never accept is refused: a type of arrest on a citation, an unknown sex; and an empty weapon entry.
        Assert.Equal(HttpStatusCode.BadRequest, (await holder.PutAsync($"/api/v1/citations/{citation}/nibrs", new { typeOfArrest = "O" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await holder.PutAsync($"/api/v1/arrests/{arrest}/nibrs", new { sex = "Q" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await holder.PutAsync($"/api/v1/arrests/{arrest}/nibrs", new { armedWith = new object?[] { null } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await holder.PutAsync($"/api/v1/arrests/{arrest}/nibrs", new { armedWith = (object?)null })).StatusCode);

        // The link flag: the arrest's incident, then one that is not linked (404), then no answer at all (400).
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PutAsync($"/api/v1/arrests/{arrest}/nibrs/links/{incident}", new { reportAsArrestee = false })).StatusCode);
        var unlinked = await CreateIncidentAsync(holder, "Another incident");
        foreach (var url in new[] { $"/api/v1/arrests/{arrest}/nibrs/links/{unlinked}", $"/api/v1/citations/{citation}/nibrs/links/{incident}" })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await holder.PutAsync(url, new { reportAsArrestee = true }), HttpStatusCode.NotFound)));
        var noAnswer = await Problem.ReadAsync(await holder.PutAsync($"/api/v1/arrests/{arrest}/nibrs/links/{incident}", new { }), HttpStatusCode.BadRequest);
        Assert.True(noAnswer.GetProperty("errors").TryGetProperty("reportAsArrestee", out _), noAnswer.GetRawText());
        Assert.False((await ArresteeAsync(holder, "arrests", arrest)).GetProperty("incidents")[0].GetProperty("reportAsArrestee").GetBoolean());

        // The citation's flag once it is linked.
        await host.SendAsAsync(holderAccount, new LinkCitationToIncidentCommand(citation, incident));
        Assert.True((await ArresteeAsync(holder, "citations", citation)).GetProperty("incidents")[0].GetProperty("reportAsArrestee").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PutAsync($"/api/v1/citations/{citation}/nibrs/links/{incident}", new { reportAsArrestee = false })).StatusCode);
        Assert.False((await ArresteeAsync(holder, "citations", citation)).GetProperty("incidents")[0].GetProperty("reportAsArrestee").GetBoolean());

        // Opened, the arrest takes its editor's lock, and anyone else is refused with the holder named.
        await JsonAsync(await holder.PostAsync($"/api/v1/arrests/{arrest}/open"));
        Assert.Equal("record.lock.required", Problem.Code(await Problem.ReadAsync(
            await holder.PutAsync($"/api/v1/arrests/{arrest}/nibrs", details with { age = "37" }), HttpStatusCode.Conflict)));
        Assert.Equal("record.lock.required", Problem.Code(await Problem.ReadAsync(
            await holder.PutAsync($"/api/v1/arrests/{arrest}/nibrs/links/{incident}", new { reportAsArrestee = true }), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/arrests/{arrest}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PutAsync($"/api/v1/arrests/{arrest}/nibrs", details with { age = "37" })).StatusCode);
        var locked = await Problem.ReadAsync(await other.PutAsync($"/api/v1/arrests/{arrest}/nibrs", details), HttpStatusCode.Conflict);
        Assert.Equal(holderAccount.UserId, locked.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.Equal("37", (await ArresteeAsync(holder, "arrests", arrest)).GetProperty("details").GetProperty("age").GetString());
    }

    [Fact]
    public async Task TheLinkFlag_OfAVoidedOrArchivedIncident_StaysAsItIs()
    {
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(officerAccount);
        foreach (var (status, code) in new[] { (RecordStatus.Archived, "incident.link.archived"), (RecordStatus.Voided, "incident.link.voided") })
        {
            var incident = await CreateIncidentAsync(officer, $"Disorderly conduct, then {status}");
            var arrest = await CreateArrestAsync(officer, incidentId: incident);
            var citation = await CreateCitationAsync(officer);
            await host.SendAsAsync(officerAccount, new LinkCitationToIncidentCommand(citation, incident));
            await host.SetIncidentStatusAsync(incident, status);

            foreach (var url in new[] { $"/api/v1/arrests/{arrest}/nibrs/links/{incident}", $"/api/v1/citations/{citation}/nibrs/links/{incident}" })
            {
                var problem = await Problem.ReadAsync(await officer.PutAsync(url, new { reportAsArrestee = false }), HttpStatusCode.UnprocessableEntity);
                Assert.Equal(code, Problem.Code(problem));
                Assert.Equal(incident, problem.GetProperty("incidentId").GetGuid());
            }
            var links = (await ArresteeAsync(officer, "arrests", arrest)).GetProperty("incidents");
            Assert.True(Assert.Single(links.EnumerateArray()).GetProperty("reportAsArrestee").GetBoolean());
        }
    }

    [Fact]
    public async Task TheLinkFlag_OfAnIncidentTheCallerMayNotRead_IsNotFound()
    {
        // An agency whose Officer role writes arrests but does not read incidents.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead).ToArray());
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var withoutIncidents = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(supervisor, "An incident out of the officer's reach");
        var arrest = await CreateArrestAsync(supervisor, incidentId: incident);

        var problem = await Problem.ReadAsync(
            await withoutIncidents.PutAsync($"/api/v1/arrests/{arrest}/nibrs/links/{incident}", new { reportAsArrestee = false }), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(problem));
        Assert.Equal("The arrest is not linked to that incident.", problem.GetProperty("detail").GetString());
        Assert.True((await ArresteeAsync(supervisor, "arrests", arrest)).GetProperty("incidents")[0].GetProperty("reportAsArrestee").GetBoolean());
    }

    [Fact]
    public async Task AnArrestsDescriptors_TakeNothingFromTheNameIndex_ForAWriterWithoutNameRead()
    {
        // An agency whose Officer role writes arrests but does not read names.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.NameRead).ToArray());
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var withoutNames = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var notHispanic = await host.AddPicklistItemAsync(agency, PicklistTypes.Ethnicity, "N", "Not Hispanic or Latino");

        // Born in 1985: 41 on the arrest's date, 20 Nov 2026. The arrest's snapshot of the person keeps the date of
        // birth (shown to every reader of the arrest); the ethnicity is read from the name record.
        var born = await JsonAsync(await supervisor.PostAsync("/api/v1/names", new
        {
            nameType = "Person", lastOrBusinessName = "Marsh", firstName = "Eli", dateOfBirth = "1985-03-02", ethnicityId = notHispanic,
        }), HttpStatusCode.Created);
        var nameId = born.GetProperty("name").GetProperty("id").GetGuid();
        var arrest = await CreateArrestAsync(supervisor, nameId);
        var blank = new { typeOfArrest = "O", arrestOffenseCode = "90C" };

        // Without name.read the view shows no descriptor suggestion, and a save fills only from the arrest's own record:
        // the age from the snapshot, never the name record's ethnicity.
        Assert.Equal(JsonValueKind.Null, (await ArresteeAsync(withoutNames, "arrests", arrest)).GetProperty("suggestions").GetProperty("age").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await withoutNames.PutAsync($"/api/v1/arrests/{arrest}/nibrs", blank)).StatusCode);
        var filled = (await ArresteeAsync(supervisor, "arrests", arrest)).GetProperty("details");
        Assert.Equal("41", filled.GetProperty("age").GetString());
        Assert.Equal(JsonValueKind.Null, filled.GetProperty("ethnicity").ValueKind);

        // A reader of names gets the ethnicity too.
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/arrests/{arrest}/nibrs", blank)).StatusCode);
        Assert.Equal("N", (await ArresteeAsync(supervisor, "arrests", arrest)).GetProperty("details").GetProperty("ethnicity").GetString());

        // The arrest's own save by the writer without name.read keeps a followed age in step with the arrest date
        // (35 in 2020), keeps the ethnicity it may not read as it is, and reads nothing new from the name.
        Assert.Equal(HttpStatusCode.NoContent, (await withoutNames.PostAsync($"/api/v1/arrests/{arrest}/lock")).StatusCode);
        var saved = await withoutNames.SaveAsync($"/api/v1/arrests/{arrest}", new { nameId, arrestedAt = "2020-11-20T15:00:00" });
        Assert.True(saved.IsSuccessStatusCode, $"{(int)saved.StatusCode} {await saved.Content.ReadAsStringAsync()}");
        Assert.Equal(HttpStatusCode.NoContent, (await withoutNames.DeleteAsync($"/api/v1/arrests/{arrest}/lock")).StatusCode);
        var afterSave = (await ArresteeAsync(supervisor, "arrests", arrest)).GetProperty("details");
        Assert.Equal("35", afterSave.GetProperty("age").GetString());
        Assert.Equal("N", afterSave.GetProperty("ethnicity").GetString());

        // With no snapshot every descriptor would come from the name record: none for the writer without name.read.
        var unsnapshotted = await CreateArrestAsync(supervisor, nameId);
        await host.RemoveArrestSnapshotAsync(unsnapshotted);
        Assert.Equal(HttpStatusCode.NoContent, (await withoutNames.PutAsync($"/api/v1/arrests/{unsnapshotted}/nibrs", blank)).StatusCode);
        var nothing = (await ArresteeAsync(supervisor, "arrests", unsnapshotted)).GetProperty("details");
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (nothing.GetProperty("age").ValueKind, nothing.GetProperty("ethnicity").ValueKind));
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/arrests/{unsnapshotted}/nibrs", blank)).StatusCode);
        Assert.Equal("41", (await ArresteeAsync(supervisor, "arrests", unsnapshotted)).GetProperty("details").GetProperty("age").GetString());
    }

    [Fact]
    public async Task AGroupBArrestReport_IsAcceptedAndDeletedOverHttp()
    {
        var recordsAccount = await host.CreateUserAsync(RoleNames.Records);
        using var records = await host.SignedInAsync(recordsAccount);
        var arrest = await GroupBArrestAsync(records, recordsAccount);
        var nibrs = $"/api/v1/arrests/{arrest}/nibrs";

        var status = (await ArresteeAsync(records, "arrests", arrest)).GetProperty("reportStatus");
        Assert.Equal("GroupBArrest", status.GetProperty("reportType").GetString());
        var fingerprint = status.GetProperty("currentFingerprint").GetString()!;

        // The fingerprint goes only to a holder of nibrs.report; an officer sees the status without it.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var officerStatus = (await ArresteeAsync(officer, "arrests", arrest)).GetProperty("reportStatus");
        Assert.Equal("GroupBArrest", officerStatus.GetProperty("reportType").GetString());
        Assert.Equal(JsonValueKind.Null, officerStatus.GetProperty("currentFingerprint").ValueKind);

        // A fingerprint that is not the one shown is a 409 and records nothing; the one shown is recorded.
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await records.PostAsync($"{nibrs}/acceptance", new { expectedFingerprint = "v1:00", acceptedOn = Yesterday }), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NoContent, (await records.PostAsync($"{nibrs}/acceptance",
            new { expectedFingerprint = fingerprint, acceptedOn = Yesterday, reference = "TX-123" })).StatusCode);
        Assert.Equal("Accepted", (await ArresteeAsync(records, "arrests", arrest)).GetProperty("reportStatus").GetProperty("status").GetString());

        // The citation route records the citation's own report only: this arrest's is not there.
        var citation = await CreateCitationAsync(records);
        await Problem.ReadAsync(await records.PostAsync($"/api/v1/citations/{citation}/nibrs/deletion", new { deletedOn = Yesterday }),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal(HttpStatusCode.NoContent, (await records.PostAsync($"{nibrs}/deletion", new { deletedOn = Yesterday })).StatusCode);
        Assert.Equal("Deleted", (await ArresteeAsync(records, "arrests", arrest)).GetProperty("reportStatus").GetProperty("status").GetString());
        await Problem.ReadAsync(await records.PostAsync($"{nibrs}/deletion", new { deletedOn = Yesterday }), HttpStatusCode.UnprocessableEntity);
    }

    /// <summary>
    /// An opened arrest for disorderly conduct (90C, Group B) with its NIBRS arrestee fields, its lock held by
    /// <paramref name="account"/>: a Group B Arrest Report with the arrest as its primary record.
    /// </summary>
    private async Task<Guid> GroupBArrestAsync(ApiClient client, TestAccount account)
    {
        var arrest = await CreateArrestAsync(client);
        await JsonAsync(await client.PostAsync($"/api/v1/arrests/{arrest}/open"));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/arrests/{arrest}/lock")).StatusCode);
        await host.SendAsAsync(account, new UpdateArrestNibrsCommand(arrest, DisorderlyConduct("36")));
        return arrest;
    }

    private static NibrsArresteeDetails DisorderlyConduct(string age) => new()
    {
        TypeOfArrest = "O", ArrestOffenseCode = "90C", ArmedWith = [new NibrsWeapon("01")], Age = age, Sex = "M", Race = "W",
    };

    // ---------------------------------------------------------------------------------------------------------------
    // Roadmap 1.10N PR 3: the property part of the view, the offense's property answer, the drug choice and the re-check
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ThePropertyAnswer_IsWrittenAndRead_AndAValueTheFbiCouldNeverAcceptIsRefused()
    {
        var account = await host.CreateUserAsync(RoleNames.Supervisor);
        using var client = await host.SignedInAsync(account);
        var id = await ReportedIncidentAsync(client, account);
        var nibrs = $"/api/v1/incidents/{id}/nibrs";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        var burglary = await CreatedIdAsync(await client.PostAsync($"{nibrs}/offenses",
            new { offenseCode = "220", details = Robbery with { Weapons = [], MethodOfEntry = "F" } }), $"{nibrs}/offenses");
        var assault = await CreatedIdAsync(await client.PostAsync($"{nibrs}/offenses",
            new { offenseCode = "13B", details = Robbery with { Weapons = [new NibrsWeapon("40")] } }), $"{nibrs}/offenses");

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"{nibrs}/offenses/{burglary}/property-loss", new { propertyLoss = "8" })).StatusCode);
        var view = await NibrsAsync(client, id);
        var answered = view.GetProperty("offenses").EnumerateArray().Single(o => o.GetProperty("id").GetGuid() == burglary);
        Assert.Equal("8", answered.GetProperty("propertyLoss").GetString());
        Assert.Empty(answered.GetProperty("drugTypesNotSeized").EnumerateArray());
        Assert.False(view.GetProperty("property").GetProperty("withheld").GetBoolean());
        Assert.Equal(["8"], view.GetProperty("property").GetProperty("segments").EnumerateArray().Select(s => s.GetProperty("lossType").GetString()));

        // The shape is the validator's (400 naming the field), what the FBI could never accept the domain's (422).
        foreach (var body in new object[]
                 {
                     new { propertyLoss = "7" },
                     new { propertyLoss = "1", drugTypesNotSeized = new[] { "Z" } },
                     new { propertyLoss = "1", drugTypesNotSeized = new[] { "A", "A" } },
                     new { propertyLoss = "1", drugTypesNotSeized = new string?[] { null } },
                     new { propertyLoss = "8", drugTypesNotSeized = new[] { "A" } },
                 })
        {
            var problem = await Problem.ReadAsync(await client.PutAsync($"{nibrs}/offenses/{burglary}/property-loss", body), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").EnumerateObject().Any(), problem.GetRawText());
        }
        Assert.Equal(Incident.PropertyLossNotUsedRefusal, Problem.Code(await Problem.ReadAsync(
            await client.PutAsync($"{nibrs}/offenses/{assault}/property-loss", new { propertyLoss = "1" }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(Incident.DrugsNotSeizedNotAllowedRefusal, Problem.Code(await Problem.ReadAsync(
            await client.PutAsync($"{nibrs}/offenses/{burglary}/property-loss", new { propertyLoss = "1", drugTypesNotSeized = new[] { "A" } }),
            HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await client.PutAsync($"{nibrs}/offenses/{Guid.NewGuid()}/property-loss", new { propertyLoss = "1" }), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await client.PutAsync($"{nibrs}/offenses/{Guid.Empty}/property-loss", new { propertyLoss = "1" }), HttpStatusCode.NotFound)));

        // Clearing it.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"{nibrs}/offenses/{burglary}/property-loss", new { propertyLoss = (string?)null })).StatusCode);
        view = await NibrsAsync(client, id);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("offenses").EnumerateArray().Single(o => o.GetProperty("id").GetGuid() == burglary)
            .GetProperty("propertyLoss").ValueKind);
    }

    [Fact]
    public async Task TheDrugChoice_IsWrittenAndRead_AndABadChoiceIs400()
    {
        var account = await host.CreateUserAsync(RoleNames.Supervisor);
        using var client = await host.SignedInAsync(account);
        var id = await ReportedIncidentAsync(client, account);
        var nibrs = $"/api/v1/incidents/{id}/nibrs";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"{nibrs}/drug-priority", new { drugTypes = new[] { "E", "a" } })).StatusCode);
        var priority = (await NibrsAsync(client, id)).GetProperty("property").GetProperty("drugPriority");
        Assert.Equal(["E", "A"], Strings(priority, "incidentChoice"));
        Assert.Equal(NibrsDrugPriorities.Texas, Strings(priority, "agencyOrder"));
        Assert.True(priority.GetProperty("agencyOrderIsStateDefault").GetBoolean());
        Assert.Empty(priority.GetProperty("reportedFirst").EnumerateArray());

        foreach (var drugTypes in new[] { new[] { "X" }, ["A", "B", "C"], ["A", "A"], ["Z"], [""] })
        {
            var problem = await Problem.ReadAsync(await client.PutAsync($"{nibrs}/drug-priority", new { drugTypes }), HttpStatusCode.BadRequest);
            Assert.True(problem.GetProperty("errors").EnumerateObject().Any(e => e.Name.Equals("drugTypes", StringComparison.OrdinalIgnoreCase)),
                problem.GetRawText());
        }

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"{nibrs}/drug-priority", new { drugTypes = Array.Empty<string>() })).StatusCode);
        Assert.Empty(Strings((await NibrsAsync(client, id)).GetProperty("property").GetProperty("drugPriority"), "incidentChoice"));
    }

    [Fact]
    public async Task TheView_WithholdsTheProperty_FromAReaderWithoutPropertyRead_AndKeepsTheAnswers()
    {
        var agency = Guid.NewGuid();
        var stolen = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "7", "Stolen");
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Analyst,
            RolePermissions.For(RoleNames.Analyst).Where(p => p != Permissions.PropertyRead).ToArray());
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(account);
        var id = await ReportedIncidentAsync(supervisor, account);
        var item = await CreatePropertyItemAsync(supervisor);
        Assert.Equal(HttpStatusCode.Created, (await supervisor.PostAsync($"/api/v1/incidents/{id}/property",
            new { propertyItemId = item, roleId = stolen, facts = new { value = 1200 } })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        var robbery = (await NibrsAsync(supervisor, id)).GetProperty("offenses").EnumerateArray().Single().GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/incidents/{id}/nibrs/offenses/{robbery}/property-loss",
            new { propertyLoss = "8" })).StatusCode);
        var full = (await NibrsAsync(supervisor, id)).GetProperty("property");
        Assert.Equal(["7", "8"], full.GetProperty("segments").EnumerateArray().Select(seg => seg.GetProperty("lossType").GetString()));
        var description = full.GetProperty("segments").EnumerateArray().Single(seg => seg.GetProperty("lossType").GetString() == "7")
            .GetProperty("descriptions").EnumerateArray().Single();
        Assert.Equal(("07", 1200L, 1), (description.GetProperty("code").GetString(), description.GetProperty("value").GetInt64(),
            description.GetProperty("itemNumbers").EnumerateArray().Single().GetInt32()));

        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));
        var response = await analyst.GetAsync($"/api/v1/incidents/{id}/nibrs");
        var text = await response.Content.ReadAsStringAsync();
        var property = (await JsonAsync(response)).GetProperty("property");
        Assert.True(property.GetProperty("withheld").GetBoolean());
        Assert.Equal(JsonValueKind.Null, property.GetProperty("segments").ValueKind);
        Assert.Equal(JsonValueKind.Null, property.GetProperty("drugPriority").ValueKind);
        IdentifierLeakAssert.NotInJson(text, "1200"); // not a bare DoesNotContain: the view's ids and timestamps are random
        // The officer's answer is incident data, not withheld.
        var answer = Assert.Single((await NibrsAsync(analyst, id)).GetProperty("offenses").EnumerateArray());
        Assert.Equal("8", answer.GetProperty("propertyLoss").GetString());
    }

    [Fact]
    public async Task TheRecheck_AnswersWhatItDid_AndASecondRunChangesNothing()
    {
        var account = await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid());
        using var client = await host.SignedInAsync(account);
        var id = await ReportedIncidentAsync(client, account);
        Assert.Equal(HttpStatusCode.NoContent, (await AcceptAsync(client, id, await FingerprintAsync(client, id))).StatusCode);

        var first = await JsonAsync(await client.PostAsync("/api/v1/nibrs/reports/recheck"));
        Assert.Equal((1, 0), (first.GetProperty("checked").GetInt32(), first.GetProperty("changed").GetInt32()));
        Assert.Equal("Accepted", (await ReportStatusAsync(client, id)).GetProperty("status").GetString());

        var second = await JsonAsync(await client.PostAsync("/api/v1/nibrs/reports/recheck"));
        Assert.Equal((1, 0), (second.GetProperty("checked").GetInt32(), second.GetProperty("changed").GetInt32()));
    }

    [Fact]
    public async Task TheCodeLists_GiveThePropertyRules()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var lists = await JsonAsync(await client.GetAsync("/api/v1/nibrs/code-lists"));
        JsonElement Offense(string code) => lists.GetProperty("offenses").EnumerateArray().Single(o => o.GetProperty("code").GetString() == code);
        string[] Answers(string code, string de7) => Strings(Offense(code).GetProperty("propertyLossAnswers").EnumerateArray()
            .Single(a => a.GetProperty("attemptedCompleted").GetString() == de7), "codes");

        Assert.True(Offense("220").GetProperty("usesProperty").GetBoolean());
        Assert.Equal(["1", "8"], Answers("220", "A"));
        Assert.Equal(["1", "8"], Answers("220", "C"));
        Assert.Empty(Answers("120", "C"));
        Assert.Equal(["1", "8"], Answers("120", "A"));
        Assert.Equal(["1"], Answers("35A", "C"));
        Assert.False(Offense("13B").GetProperty("usesProperty").GetBoolean());
        Assert.Empty(Offense("13B").GetProperty("propertyLossAnswers").EnumerateArray());

        var property = lists.GetProperty("property");
        Assert.Equal(NibrsCodes.PropertyLossType.Codes.Select(c => c.Code), property.GetProperty("lossType").GetProperty("codes").EnumerateArray().Select(c => c.GetProperty("code").GetString()));
        Assert.Equal(NibrsCodes.PropertyDescription.Codes.Count, property.GetProperty("description").GetProperty("codes").GetArrayLength());
        Assert.Equal(NibrsCodes.DrugType.Codes.Count, property.GetProperty("drugType").GetProperty("codes").GetArrayLength());
        Assert.Equal(NibrsCodes.DrugMeasurement.Codes.Count, property.GetProperty("drugMeasurement").GetProperty("codes").GetArrayLength());
        Assert.Equal(("35A", 3, "X", 2), (property.GetProperty("drugsNotSeizedOffense").GetString(), property.GetProperty("maxDrugTypesNotSeized").GetInt32(),
            property.GetProperty("drugOverThreeType").GetString(), property.GetProperty("maxDrugPriorityChoice").GetInt32()));
        Assert.Equal(NibrsDrugPriorities.ReportableCodes, Strings(property, "drugPriorityCodes"));
    }
}
