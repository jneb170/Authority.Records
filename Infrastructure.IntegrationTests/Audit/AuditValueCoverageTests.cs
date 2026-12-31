using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Audit.Values;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// The audit log keeps the old and new values of every change to a record (the owner, 31 December 2026; the 1.4 specification, "Old and new values").
/// A new entity or column is decided on, not forgotten: these tests read the whole database model.
/// </summary>
public sealed class AuditValueCoverageTests
{
    private static readonly IModel Model = ReadModel();

    private static IModel ReadModel()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost").Options, null!, null!);
        return db.Model;
    }

    private static readonly System.Reflection.Assembly Domain = typeof(Incident).Assembly;

    private static IEntityType RootOf(IEntityType type)
    {
        while (type.FindOwnership() is { } ownership)
            type = ownership.PrincipalEntityType;
        return type;
    }

    [Fact]
    public void Every_kind_of_row_of_the_domain_is_kept_or_left_out_with_a_reason()
    {
        var undecided = Model.GetEntityTypes().Where(t => !t.IsOwned() && t.ClrType.Assembly == Domain && AuditValueCatalog.RuleOf(t.ClrType) is null)
            .Select(t => t.ClrType.Name).Order().ToList();
        Assert.True(undecided.Count == 0,
            "Say in AuditValueCatalog whether the audit log keeps the old and new values of these, and why if it does not: " + string.Join(", ", undecided));

        var gone = AuditValueCatalog.Rules.Keys.Except(Model.GetEntityTypes().Select(t => t.ClrType)).Select(t => t.Name).ToList();
        Assert.True(gone.Count == 0, "No longer in the database: " + string.Join(", ", gone));
        Assert.All(AuditValueCatalog.Rules.Where(r => r.Value.Class == AuditValueClass.Left), r => Assert.False(string.IsNullOrWhiteSpace(r.Value.Why), r.Key.Name));
    }

    /// <summary>An aggregate root outside the Domain would be a record nobody decided on.</summary>
    [Fact]
    public void No_record_lives_outside_the_domain() =>
        Assert.Empty(Model.GetEntityTypes().Where(t => typeof(AggregateRoot).IsAssignableFrom(t.ClrType) && t.ClrType.Assembly != Domain));

    [Fact]
    public void A_part_names_the_records_it_belongs_to_by_columns_it_has()
    {
        foreach (var (type, rule) in AuditValueCatalog.Rules)
        {
            Assert.Equal(rule.Class == AuditValueClass.Part, rule.Owners.Count > 0);
            var entity = Model.FindEntityType(type)!;
            foreach (var owner in rule.Owners)
            {
                var (name, column) = owner == "Owner" ? ("OwnerType", "OwnerId") : (owner.Split(':')[0], owner.Split(':')[1]);
                Assert.True(entity.FindProperty(column) is not null, $"{type.Name}: {column}");
                if (owner == "Owner")
                    Assert.True(entity.FindProperty(name) is not null, $"{type.Name}: {name}");
                else
                    Assert.True(AuditValueCatalog.ByName.ContainsKey(name), $"{type.Name}: {name}");
            }
        }
    }

    [Fact]
    public void How_each_field_is_written_is_the_committed_list()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Audit", "AuditValueFields.tsv");
        var now = Fields().ToList();
        if (Environment.GetEnvironmentVariable("AUDIT_VALUE_FIELDS_OUT") is { Length: > 0 } write)
            File.WriteAllLines(write, now);
        var committed = File.ReadAllLines(path).Where(l => l.Length > 0).ToList();
        Assert.True(now.SequenceEqual(committed, StringComparer.Ordinal),
            "How the audit log writes a field changed, or a field is new. Check each line below, then regenerate Audit/AuditValueFields.tsv "
            + "(AUDIT_VALUE_FIELDS_OUT=<path> with this test):\n"
            + string.Join('\n', now.Except(committed).Select(l => "+ " + l).Concat(committed.Except(now).Select(l => "- " + l))));
    }

    /// <summary>One line for each field of each kind of row whose values are kept: what holds it, its name, how it is written, and what a reader needs besides the record.</summary>
    private static IEnumerable<string> Fields() =>
        (from type in Model.GetEntityTypes()
         where AuditValueCatalog.RuleOf(RootOf(type).ClrType) is { Class: not AuditValueClass.Left } && !AuditValueCatalog.LeftParts.Contains(type.ClrType)
         let holder = type.IsOwned() ? $"{RootOf(type).ClrType.Name}/{type.ClrType.Name}" : type.ClrType.Name
         from property in type.GetProperties()
         where !property.IsShadowProperty() && !property.IsPrimaryKey() && !property.GetContainingForeignKeys().Any(k => k.IsOwnership)
         let rule = AuditFieldRules.RuleOf(type.ClrType, property.Name, property.ClrType)
         select $"{holder}\t{property.Name}\t{(property.IsConcurrencyToken ? AuditFieldForm.Left : rule.Form)}{(rule.Form == AuditFieldForm.Number ? $":{rule.Kind}" : "")}"
                + (AuditFieldRules.NeededFor(type.ClrType.Name, property.Name) is { Count: > 0 } needed && rule.Form != AuditFieldForm.Left ? $"\t{string.Join(' ', needed)}" : ""))
        .Distinct().Order(StringComparer.Ordinal);

    /// <summary>A field shown only to holders of a permission is one that is written: a rule for a field renamed since would close nothing.</summary>
    [Fact]
    public void Every_field_that_needs_a_permission_is_a_field_that_is_written()
    {
        var written = Fields().Select(l => l.Split('\t')).Where(l => l[2] != nameof(AuditFieldForm.Left)).Select(l => (Entity: l[0].Split('/')[^1], Field: l[1])).ToHashSet();
        Assert.All(AuditFieldRules.ClosedFields, c => Assert.Contains(written, w => w.Entity == c.Entity && (c.Field == "*" || w.Field == c.Field)));
    }

    /// <summary>A part that a record's page reads with a permission of its own takes it here.</summary>
    [Theory]
    [InlineData(typeof(IncidentChargeLink), Permissions.ChargeRead)]
    [InlineData(typeof(ArrestChargeLink), Permissions.ChargeRead)]
    [InlineData(typeof(CitationChargeLink), Permissions.ChargeRead)]
    [InlineData(typeof(CitationVehicleLink), Permissions.VehicleRead)]
    [InlineData(typeof(NameInvolvement), Permissions.NameRead)]
    [InlineData(typeof(LocationInvolvement), Permissions.LocationRead)]
    [InlineData(typeof(PropertyInvolvement), Permissions.PropertyRead)]
    [InlineData(typeof(VehicleInvolvement), Permissions.VehicleRead)]
    public void A_part_read_with_a_permission_of_its_own_takes_it_in_the_log(Type part, string permission) =>
        Assert.Equal(permission, AuditValueCatalog.RuleOf(part)?.Permission);

    /// <summary>What the masking rules of the log's other rows call an identifier or a secret is never written as it is.</summary>
    [Fact]
    public void An_identifier_or_a_secret_is_never_kept_as_it_is_but_for_where_something_is()
    {
        string[] places = ["Address", "StreetAddress", "StreetNumber", "CrossStreetName", "RestrainedStreet"];
        var readable = Model.GetEntityTypes().Where(t => AuditValueCatalog.RuleOf(RootOf(t).ClrType) is { Class: not AuditValueClass.Left })
            .SelectMany(t => t.GetProperties().Where(p => !p.IsShadowProperty()), (t, p) => (Type: t.ClrType, Property: p))
            .Where(f => AuditIdentifierNames.LooksLikeIdentifier(f.Property.Name)
                        && AuditFieldRules.RuleOf(f.Type, f.Property.Name, f.Property.ClrType).Form is AuditFieldForm.Text or AuditFieldForm.Kept)
            .Select(f => (Name: $"{f.Type.Name}.{f.Property.Name}", f.Property.Name)).DistinctBy(f => f.Name).ToList();

        Assert.Equal(["EvidenceItem.TagNumber"], readable.Where(f => !places.Contains(f.Item2)).Select(f => f.Name));
    }

    [Fact]
    public void A_files_bytes_and_a_value_of_no_plain_type_are_only_said_to_have_changed()
    {
        Assert.Equal(AuditFieldForm.Said, AuditFieldRules.RuleOf(typeof(Incident), "Photo", typeof(byte[])).Form);
        Assert.Equal(AuditFieldForm.Said, AuditFieldRules.RuleOf(typeof(Incident), "Anything", typeof(object)).Form);
        Assert.Equal(AuditFieldForm.Said, AuditFieldRules.RuleOf(typeof(Incident), "ApiKey", typeof(string)).Form);
        Assert.Equal(new AuditFieldRule(AuditFieldForm.Number, AuditIdentifier.SocialSecurityNumber), AuditFieldRules.RuleOf(typeof(Name), "SocialSecurityNumber", typeof(string)));
    }
}
