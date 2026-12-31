using System.Text.RegularExpressions;
using FluentValidation;
using Modules.Records.Application.Configurations.AddedFields;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// The requests of an agency's own fields (roadmap 4.11 PR 1): what the validators refuse and on which field, and the report's built-in
/// fields held to the incident screens' labels, so that the page keeps pointing to the right one.
/// </summary>
public sealed partial class AddedFieldRequestTests
{
    private static readonly SaveAddedFieldCommand Good = new(
        Id: null, AddedFieldLimits.IncidentRecordType, "Reporter's IP address", Help: null, AddedFieldKind.IpAddress, "ReportingParty",
        Locked: false, Restricted: false, Required: false, Prints: true);

    private static readonly SaveAddedFieldCommand Change = Good with { Id = Guid.NewGuid(), Edition = 3 };

    [Fact]
    public void A_whole_field_is_taken_new_or_changed()
    {
        Assert.Empty(Refused(Good));
        Assert.Empty(Refused(Good with { AboutRole = null, Help = "", Required = true, Prints = false }));
        Assert.Empty(Refused(Change));
    }

    [Fact]
    public void Each_refusal_is_on_the_field_it_is_about()
    {
        Assert.Equal(["Name"], Refused(Good with { Name = " " }));
        Assert.Equal(["Name"], Refused(Good with { Name = null! }));
        Assert.Equal(["Name"], Refused(Good with { Name = new string('n', 61) }));
        Assert.Equal(["Help"], Refused(Good with { Help = new string('h', 201) }));
        Assert.Equal(["Kind"], Refused(Good with { Kind = null }));
        Assert.Equal(["Kind"], Refused(Good with { Kind = (AddedFieldKind)42 }));
        Assert.Equal(["AboutRole"], Refused(Good with { AboutRole = "" }));
        Assert.Equal(["Required"], Refused(Good with { Required = true, Locked = true }));
        Assert.Equal(["Required"], Refused(Good with { Required = true, Restricted = true }));
        Assert.Equal(["RecordType"], Refused(Good with { RecordType = "Arrest" }));
    }

    [Fact]
    public void A_change_names_the_edition_it_was_made_from()
    {
        Assert.Equal(["Edition"], Refused(Change with { Edition = null }));
        Assert.Equal(["Edition"], Refused(new SetAddedFieldActiveCommandValidator(), new SetAddedFieldActiveCommand(Guid.NewGuid(), true, null)));
        Assert.Equal(["Edition"], Refused(new DeleteAddedFieldCommandValidator(), new DeleteAddedFieldCommand(Guid.NewGuid(), null)));
    }

    [Fact]
    public void An_order_names_each_field_once()
    {
        var (validator, id) = (new SetAddedFieldOrderCommandValidator(), Guid.NewGuid());
        Assert.Empty(Refused(validator, new SetAddedFieldOrderCommand([id, Guid.NewGuid()])));
        Assert.Equal(["FieldIds"], Refused(validator, new SetAddedFieldOrderCommand([id, id])));
        Assert.Equal(["FieldIds"], Refused(validator, new SetAddedFieldOrderCommand([])));
    }

    [Fact]
    public void A_checked_value_has_a_kind_and_a_longest_length_longer_than_any_answer()
    {
        var validator = new CheckAddedFieldValueQueryValidator();
        Assert.Empty(Refused(validator, new CheckAddedFieldValueQuery(AddedFieldKind.ReferenceNumber, new string('1', AddedFieldKinds.ReferenceNumberMaxLength + 1))));
        Assert.Equal(["Value"], Refused(validator, new CheckAddedFieldValueQuery(AddedFieldKind.Number, new string('1', 201))));
        Assert.Equal(["Kind"], Refused(validator, new CheckAddedFieldValueQuery(null, "1")));
    }

    // ---- The report's own fields ----

    [Theory]
    [InlineData("Case number", "Incident number")]
    [InlineData("  CASE  number ", "Incident number")]
    [InlineData("DOB", "Date of birth (age)")]
    [InlineData("License plate", "Plate seen")]
    [InlineData("Reporter's IP address", null)]
    public void A_name_the_report_has_leads_to_its_field_by_what_people_call_it_too(string typed, string? label) =>
        Assert.Equal(label, BuiltInIncidentFields.Find(typed, StateProfile.Texas)?.Label);

    /// <summary>What only a Texas report has is never pointed out to an agency elsewhere, which would look for it in vain.</summary>
    [Fact]
    public void A_field_that_only_Texas_law_asks_for_is_known_in_Texas_alone()
    {
        var oklahoma = StateProfile.FromConfigValue("OK");
        Assert.NotNull(BuiltInIncidentFields.Find("Foster home", StateProfile.Texas));
        Assert.Null(BuiltInIncidentFields.Find("Foster home", oklahoma));
        Assert.NotNull(BuiltInIncidentFields.Find("Case number", oklahoma));
        // The section is on every report, whatever the state.
        Assert.Equal("Is this family violence?", BuiltInIncidentFields.Find("Family violence", oklahoma)?.Label);
    }

    [Fact]
    public void No_name_leads_to_two_fields()
    {
        var names = BuiltInIncidentFields.All.SelectMany(f => f.AlsoCalled.Prepend(f.Label)).Select(AddedFieldLimits.Fold).ToList();
        Assert.Equal(names.Distinct(), names);
    }

    [Fact]
    public void The_reports_own_fields_are_the_ones_its_screens_show()
    {
        var shown = LabelsOnTheIncidentScreens();
        Assert.True(shown.Count > 100, $"Only {shown.Count} labels were read from the incident screens: has how they are written changed?");
        var folded = shown.Select(AddedFieldLimits.Fold).ToHashSet();

        var gone = BuiltInIncidentFields.All.Select(f => f.Label).Where(l => !folded.Contains(AddedFieldLimits.Fold(l)));
        Assert.True(!gone.Any(), $"No incident screen shows these any more, so BuiltInIncidentFields should not point to them: {string.Join(", ", gone)}.");

        var known = BuiltInIncidentFields.All.SelectMany(f => f.AlsoCalled.Prepend(f.Label)).Concat(NoField).Select(AddedFieldLimits.Fold).ToHashSet();
        var missing = shown.Where(l => !known.Contains(AddedFieldLimits.Fold(l))).Order();
        Assert.True(!missing.Any(), "The incident screens show these. Add each to BuiltInIncidentFields (a field an agency might add again) or to NoField here "
            + $"(a heading, a button, a filter, a part of another field): {string.Join(", ", missing)}.");
        Assert.Empty(NoField.Where(l => !folded.Contains(AddedFieldLimits.Fold(l))));
    }

    /// <summary>What the incident screens label that no agency would add as a field.</summary>
    private static readonly string[] NoField =
    [
        // Buttons, regions and the headings of lists.
        "Add a person", "Add an assisting officer from the agency", "Add property to the report", "Add to report", "Approve", "Approve and reopen",
        "Approve my report", "Arrests", "Ask to reopen", "Automatic", "Breadcrumb", "Citations", "Copied", "Decline request", "Drug lines", "Filter incidents",
        "Incident pages", "Incidents", "Name the transporting officer from the agency", "Narratives", "New incident", "NIBRS administrative segment",
        "NIBRS offenders", "NIBRS offenses", "NIBRS victims", "Reopen request actions", "Report status actions", "Return to author", "Review actions", "Save",
        "Save facts", "Submit for review", "Withdraw request", "Withdraw submission", "Recovered vehicles", "Stolen vehicles",
        // The list's filters, and what the record says of itself.
        "Created from", "Created to", "Incident # contains", "Updated", "Report\u2019s copy taken", "VIN check", "Why withheld", "The state's confirmation number",
        // What a dialog asks once.
        "Corrected incident number", "Why are you correcting it?", "Reason", "All four conditions are met",
        "Which occurrence (occurred from)", "Which occurrence (occurred to)", "Which occurrence (reported on)",
        // Parts of another field, or names too general to mean one.
        "Agency", "Date", "Type", "Where", "measurement", "Description at the time", "Sex / race", "Not identified (an unknown person)",
        "Property description", "The value is unknown", "Value unknown", "Total value (whole dollars)", "Value (whole dollars)",
        "Officer's agency ORI, if not ours", "Property involved: answer",
        // Records' check after approval (post-MVP item 14): its lists, their filters and buttons, and what changed on a report.
        "A supplement was added", "A supplement was approved", "A supplement\u2019s text was changed", "Approved", "Changed after approval",
        "Narrow the list", "Officer", "Pages of reports for Records to check", "Records check actions", "Records check lists", "To check", "Unit",
        "With the officer",
        // Starting a report by type (roadmap 4.13): the list's filter, what a duplicate question asks, and the narrative's own box.
        "Find a kind of report", "How you know they are somebody else", "What you saw and did",
        // The vehicle burglary page: an item's parts, the questions that decide an answer for the state report, and the lines of that block.
        "What was taken", "Kind of item", "Make", "Model", "Value, in dollars", "Was it attached to the car?", "How you know it is another item",
        "Which kind of place?", "Do we know who did it?", "What kind of bias?", "Was it cargo: goods being moved in commerce?",
        "Property", "Offender", "Alcohol, drugs or a computer", "It has been recovered", "Date recovered",
        // The assault page's.
        "What did they do?", "Was a weapon or force used?", "Something else, from the state’s full list", "Not saved",
        // The theft page's, and a business typed in under Who.
        "What kind of theft?", "Was any force or threat used, or did the victim resist?", "Name of the business",
        // The burglary page's, and what one damaged thing is called on the vandalism page.
        "What was damaged", "Kind of thing", "Cost to repair or replace, in dollars",
        "Did they get in?", "How did they get in?", "Did they use force?",
        // The fraud page's, where a loss is what was lost and not taken.
        "What kind of fraud?", "What was lost", "How much, in dollars", "It happened online",
        // The stolen vehicle page's: the vehicle, which has its own record, and what is asked of whoever took it.
        "Kind of vehicle", "Year", "State of the plate", "State of the plate not known", "Why the VIN is right", "How you know it is another vehicle",
        "Did they take the vehicle?", "Value of the vehicle, in dollars", "Has it been found?", "Date it was found", "Where it was found",
        "Did that person ever have permission to use it?",
        // The page of drugs or a weapon found: each kind of thing, a drug's amount, and what is asked of whoever had it.
        "A weapon", "Drug equipment", "What kind of weapon?", "Which drug?", "Amount", "Measured in", "Amount not known yet",
        "What they were doing", "What was found", "Do we know who had it?", "Nobody saw anyone", "Nobody was there, and nobody was seen",
        // The missing person page's reminder: when the report came in, as "Reported on" says it.
        "Report received",
        // A burglary whose robbery beside it is owed.
        "Robbery (120)",
        // "Change type" on a draft: the type to change to, and what the change does.
        "Type of report", "Comes off", "Goes on", "Stays", "Your answers",
        // What the submission check says is missing.
        "a description", "a location", "a narrative", "an offense", "the family violence section", "the occurred date and time",
        // The family violence section's headings and what it lists; the assessment is asked only where the agency switched it on.
        "The call", "Notices the law asks for", "Clear the answers about a foster home and the military", "What is still owed, and what to know",
        "Victim", "Victims", "Victim not listed", "Photographs", "Lethality assessment",
        // The Texas addendum's drug seizure and sexual assault segments, which stand beside the national fields.
        "Drug types not seized", "How many seized", "Offender number", "Victim number", "Relationship of the victim to the offender", "Texas sex offenses", "Weapons or force",
    ];

    /// <summary>
    /// The labels of the incident screens and of the property and vehicle parts on them, as their files write them: a field's label, a
    /// group's legend, a term, a <c>dt</c>, and the values of a map of labels. The FBI's or the state's number of an element after one is left out.
    /// </summary>
    private static List<string> LabelsOnTheIncidentScreens()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Authority.Records.sln")))
            root = root.Parent ?? throw new InvalidOperationException("The repository was not found.");
        var features = Path.Combine(root.FullName, "web", "src", "features");
        var files = Directory.EnumerateFiles(Path.Combine(features, "incidents"), "*.ts*", SearchOption.AllDirectories)
            .Append(Path.Combine(features, "property", "IncidentPropertySection.tsx"))
            .Append(Path.Combine(features, "property", "reportFacts.ts"))
            .Append(Path.Combine(features, "vehicles", "IncidentVehiclesSection.tsx"))
            .Where(f => !f.Contains(".test.", StringComparison.Ordinal));
        return files.Select(File.ReadAllText)
            .SelectMany(source => Attribute().Matches(source).Concat(Term().Matches(source)).Concat(AnsweringOfficer().Matches(source)).Select(m => m.Groups[1].Value)
                .Concat(LabelMap().Matches(source).SelectMany(map => MapValue().Matches(map.Groups[1].Value).Select(m => m.Groups[1].Value))))
            .Select(label => ElementNumber().Replace(label, string.Empty).Trim())
            .Where(label => label.Length > 0)
            .Distinct(StringComparer.Ordinal).ToList();
    }

    [GeneratedRegex(@"\b(?:label|legend|term)=""([^""]+)""")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"<dt[^>]*>([^<{]+)<")]
    private static partial Regex Term();

    [GeneratedRegex(@"answeringLabel: '(Reporting officer)'")]
    private static partial Regex AnsweringOfficer();

    [GeneratedRegex(@"const \w*[lL]abels\b[^=]*= \{(.*?)\n\}", RegexOptions.Singleline)]
    private static partial Regex LabelMap();

    [GeneratedRegex(@":\s*'([^']+)'")]
    private static partial Regex MapValue();

    [GeneratedRegex(@"\s*\((?:DE [^)]*|T\d[^)]*)\)")]
    private static partial Regex ElementNumber();

    private static IEnumerable<string> Refused(SaveAddedFieldCommand command) => Refused(new SaveAddedFieldCommandValidator(), command);

    private static IEnumerable<string> Refused<T>(IValidator<T> validator, T request) =>
        validator.Validate(request).Errors.Select(e => e.PropertyName).Distinct();
}
