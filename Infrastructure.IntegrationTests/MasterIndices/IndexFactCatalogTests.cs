using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.History;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Which fields of an index record keep their past values (roadmap 1.29, D3): every one the database holds is in the catalog or says why it is not, so a
/// field added later can't be forgotten.
/// </summary>
public sealed class IndexFactCatalogTests : MasterIndexHarness
{
    /// <summary>The entities whose past values are kept, as the model has them: a name, and every kind of its detail rows.</summary>
    private static bool IsKept(Type type) => type == typeof(Name) || typeof(NameProfileItem).IsAssignableFrom(type);

    [Fact]
    public async Task Every_field_of_a_name_and_of_its_detail_rows_keeps_its_past_values_or_says_why_not()
    {
        await using var db = CreateDb();
        var entities = db.Model.GetEntityTypes().Where(e => IsKept(e.ClrType)).ToList();
        Assert.Equal(1 + NameProfileItemKinds.All.Count, entities.Count);

        var problems = new List<string>();
        foreach (var entity in entities)
        {
            var kept = IndexFactCatalog.Of(entity.ClrType).SelectMany(f => f.Parts).Select(p => p.Property).ToList();
            var notKept = IndexFactCatalog.NotKept.GetValueOrDefault(entity.ClrType) ?? new Dictionary<string, string>();
            var mapped = entity.GetProperties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            problems.AddRange(mapped.Where(p => !kept.Contains(p) && !notKept.ContainsKey(p)).Select(p => $"{entity.ClrType.Name}.{p}: neither kept nor excused"));
            problems.AddRange(mapped.Where(p => kept.Contains(p) && notKept.ContainsKey(p)).Select(p => $"{entity.ClrType.Name}.{p}: kept and excused"));
            problems.AddRange(kept.Concat(notKept.Keys).Where(p => !mapped.Contains(p)).Select(p => $"{entity.ClrType.Name}.{p}: not in the model"));
            problems.AddRange(kept.GroupBy(p => p).Where(g => g.Count() > 1).Select(g => $"{entity.ClrType.Name}.{g.Key}: in two fields"));
        }

        Assert.True(problems.Count == 0, "Add the field to IndexFactCatalog.Fields, or to NotKept with the reason: " + string.Join("; ", problems));
    }

    [Fact]
    public void A_key_is_one_field_and_fits_its_column()
    {
        Assert.Equal(IndexFactCatalog.Fields.Count, IndexFactCatalog.Fields.Select(f => (f.SubjectType, f.Key)).Distinct().Count());
        Assert.All(IndexFactCatalog.Fields, f =>
        {
            Assert.Matches("^[a-z]+(-[a-z]+)*$", f.Key);
            Assert.InRange(f.Key.Length, 1, IndexFact.FieldMaxLength);
            Assert.True(MasterIndexTypes.IsSupported(f.SubjectType));
            Assert.Same(f, IndexFactCatalog.Find(f.SubjectType, f.Key));
            Assert.Equal(f.Parts.Count, f.Parts.Select(p => p.Key).Distinct().Count());
            // Prose stands alone: in a value of several parts nobody would read it before an order is carried out.
            Assert.True(f.Parts.Count == 1 || f.Parts.All(p => p.Kind != IndexFactPartKind.Prose), f.Key);
        });
    }

    /// <summary>
    /// Stored with every fact, so a key renamed or dropped here leaves facts that no screen can name. Add to this list, never change it.
    /// </summary>
    [Fact]
    public void No_key_was_renamed()
    {
        string[] keys =
        [
            "address", "alias", "birth-date", "citizen", "closed-on", "contact", "deceased-date", "drivers-license", "email", "employer", "ethnicity", "eyes",
            "fbi-number", "fingerprint-class", "hair", "height", "identifier", "local-number", "mark", "mark-description", "modus-operandi", "name",
            "organization-type", "other-birth-date", "other-phone", "place-of-birth", "primary-address", "primary-phone", "race", "secondary-address", "sex",
            "skin-tone", "ssn", "type", "unidentified", "weight", "work-phone",
        ];
        Assert.Equal(keys, IndexFactCatalog.Fields.Where(f => f.SubjectType == MasterIndexTypes.Name).Select(f => f.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_proposal_can_hold_only_fields_that_a_name_has_and_keeps()
    {
        var kept = IndexFactCatalog.Of(typeof(Name)).SelectMany(f => f.Parts).Select(p => p.Property).ToHashSet(StringComparer.Ordinal);
        Assert.All(typeof(NameProposedValues).GetProperties().Where(p => p.CanWrite), p => Assert.Contains(p.Name, kept));
    }
}
