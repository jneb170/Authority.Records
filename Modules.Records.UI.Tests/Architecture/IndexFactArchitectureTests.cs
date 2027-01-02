using System.Text.RegularExpressions;
using Modules.Records.Application.History;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// Roadmap 1.29, D4: the past values of an index record are written by the context's save, which reads them from the change tracker. A bulk update or raw
/// SQL on a field of the catalog would change the record and leave its history saying nothing, and one on the store itself would change what was
/// recorded, so this scan refuses both in the product's source, but for a closed list.
/// <para>
/// A court order's own writes go by the store catalog's table names (<c>CourtOrderTables</c>, <c>CourtOrderSealWriter</c>), which this scan does not see:
/// they must leave no fact (D15), and the tests of the orders say what they do to the store.
/// </para>
/// </summary>
public sealed partial class IndexFactArchitectureTests
{
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Picklists/Commands/ConvertLegacyDescriptorCodes/ConvertLegacyDescriptorCodesHandler.cs"] =
            "It writes a code's new id where the old one was, on the names and in the facts alike: the same value, so no change of any record.",
        ["Modules.Records.Application/CourtOrderRegister/CourtOrderPastValues.cs"] =
            "What a court order does to a record leaves no trail of it: the seal closes the past values of a field that a custodian cleared, and its lift opens them.",
    };

    /// <summary>The tables and sets of the records whose past values are kept, and of the store.</summary>
    private static readonly string[] Sets =
    [
        "Names", "NameAliases", "NameAdditionalDatesOfBirth", "NameIdentifiers", "NameAddresses", "NameEmails", "NameEmployers", "NameScarsMarksTattoos",
        "NameOrganizationContacts", "IndexFacts", "IndexFactState", "IndexFactStates",
    ];

    [Fact]
    public void Nothing_changes_a_kept_field_or_the_store_past_the_save()
    {
        var root = EvidenceAppendOnlyArchitectureTests.FindSolutionRoot();
        var found = EvidenceAppendOnlyArchitectureTests.ProductFiles(root)
            .ToDictionary(path => path, path => Offences(File.ReadAllText(Path.Combine(root, path))))
            .Where(f => f.Value.Count > 0).ToDictionary(f => f.Key, f => f.Value);

        var offenders = found.Where(f => !Allowed.ContainsKey(f.Key)).Select(f => $"{f.Key}: {string.Join(", ", f.Value)}").ToList();
        Assert.True(offenders.Count == 0,
            "These files change a field whose past values are kept, or the store of them, past the context's save (roadmap 1.29, D4): change the tracked "
            + "record instead.\n" + string.Join("\n", offenders));
        // One that no longer does leaves the list.
        Assert.All(Allowed.Keys, path => Assert.Contains(path, found.Keys));
    }

    [Theory]
    [InlineData("await db.Names.Where(n => n.Id == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryPhone, (string?)null), ct);", true)]
    [InlineData("var rows = db.Names;\nawait rows.ExecuteUpdateAsync(s => s\n    .SetProperty(n => n.ContentVersion, v)\n    .SetProperty(\n        (n) => n.RaceId, race), ct);", true)]
    [InlineData("await db.IndexFacts.ExecuteDeleteAsync(ct);", true)]
    [InlineData("await db.IndexFacts.ExecuteUpdateAsync(s => s.SetProperty(f => f.RecordedAtUtc, now), ct);", true)]
    [InlineData("const string Sql = \"DELETE FROM \\\"NameEmails\\\"\";", true)]
    [InlineData("const string Sql = \"\"\"\n  UPDATE \"Names\" SET \"FirstName\" = NULL\n  \"\"\";", true)]
    [InlineData("await db.Names.ExecuteUpdateAsync(s => s.SetProperty(n => n.LockedByUserId, (Guid?)null), ct);", false)]
    [InlineData("// await db.IndexFacts.ExecuteDeleteAsync(ct);\nvar facts = db.IndexFacts.Where(f => f.SubjectId == id);", false)]
    [InlineData("await db.OutboxMessages.ExecuteDeleteAsync(ct);", false)]
    [InlineData("await db.NameReadModels.Where(r => !db.Names.Any(n => n.Id == r.NameId)).ExecuteDeleteAsync(ct);", false)]
    [InlineData("await db.IndexFacts.Where(f => !db.Incidents.Any(i => i.Id == f.SourceOwnerId)).ExecuteDeleteAsync(ct);", true)]
    public void The_scan_finds_a_bulk_change_or_sql_and_nothing_else(string source, bool isOffence) =>
        Assert.Equal(isOffence, Offences(source).Count > 0);

    private static readonly HashSet<string> KeptFields =
        IndexFactCatalog.Fields.SelectMany(f => f.Parts).Select(p => p.Property).ToHashSet(StringComparer.Ordinal);

    private static List<string> Offences(string source)
    {
        source = EvidenceAppendOnlyArchitectureTests.WithoutComments(source);
        // Any bulk change of a column that a kept field has, whatever the set is called where it is made.
        var offences = SetsColumn().Matches(source).Select(m => m.Groups["column"].Value).Where(KeptFields.Contains).Select(c => $"sets {c}").ToList();
        offences.AddRange(EvidenceAppendOnlyArchitectureTests.Statements(source).Select(WithoutConditions)
            .Where(s => (s.Contains("ExecuteDelete", StringComparison.Ordinal) && Sets.Any(set => Names(s, set)))
                        || (s.Contains("ExecuteUpdate", StringComparison.Ordinal) && Names(s, "IndexFact")))
            .Select(_ => "a bulk statement"));
        offences.AddRange(ChangesBySql().Matches(source).Select(m => m.Groups["table"].Value).Where(t => Sets.Contains(t, StringComparer.OrdinalIgnoreCase)).Select(t => $"SQL on {t}"));
        return offences.Distinct().ToList();

        static bool Names(string statement, string set) => Regex.IsMatch(statement, $@"\.{set}\w*\b|Set<{set}\w*>");
    }

    /// <summary>A statement without what stands in its <c>Where</c>s: a table that is only asked there is not the one that is changed.</summary>
    private static string WithoutConditions(string statement)
    {
        const string where = ".Where(";
        for (var from = statement.IndexOf(where, StringComparison.Ordinal); from >= 0; from = statement.IndexOf(where, from + where.Length, StringComparison.Ordinal))
        {
            var (start, depth) = (from + where.Length, 1);
            var end = start;
            for (; end < statement.Length && depth > 0; end++)
                depth += statement[end] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
                statement = statement.Remove(start, end - 1 - start);
        }
        return statement;
    }

    [GeneratedRegex(@"\bSetProperty\(\s*(\w+|\(\s*\w+\s*\))\s*=>\s*\w+\.(?<column>\w+)")]
    private static partial Regex SetsColumn();

    [GeneratedRegex(@"\b(UPDATE|DELETE\s+FROM|INSERT\s+INTO|TRUNCATE(\s+TABLE)?|MERGE\s+INTO)\s+(ONLY\s+)?\\?""*(?<table>\w+)", RegexOptions.IgnoreCase)]
    private static partial Regex ChangesBySql();
}
