using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.UpdatePropertyItemDetails;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.PropertyItems;

/// <summary>
/// A property item's serial and owner-applied numbers never reach the audit trail (CJIS AU-3(3)): a create or a save
/// is recorded with a token for each number, or none, and never the number itself.
/// </summary>
public sealed class PropertyAuditRedactionTests
{
    private const string Serial = "C02XK1234";
    private const string OwnerApplied = "TXDL12345678";

    private static PropertyItemDetailsInput Laptop() => new()
    {
        PropertyDescriptionCode = "07",
        IsIdentifiable = true,
        Make = "Apple",
        SerialNumberState = PropertySerialStates.Known,
        SerialNumber = Serial,
        OwnerAppliedNumber = OwnerApplied,
    };

    public static TheoryData<object> Requests() =>
    [
        new CreatePropertyItemCommand(Laptop()),
        new UpdatePropertyItemDetailsCommand(Guid.NewGuid(), Laptop()),
    ];

    [Theory]
    [MemberData(nameof(Requests))]
    public void TheNumbersAreTokenizedOrLeftOut_NeverRecorded(object request)
    {
        foreach (var tokenizer in new IAuditIdentifierTokenizer[] { new LengthTokenizer(), new NoAuditIdentifierTokenizer() })
        {
            var criteria = AuditCriteria.Serialize(request, tokenizer);

            Assert.DoesNotContain(Serial, criteria);
            Assert.DoesNotContain(OwnerApplied, criteria);
            Assert.Contains("Apple", criteria); // the rest of the item is recorded
        }

        Assert.Contains($"token:{AuditIdentifier.SerialNumber}:{Serial.Length}", AuditCriteria.Serialize(request, new LengthTokenizer()));
    }

    private sealed class LengthTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) => $"token:{identifier}:{value.Length}";
    }
}

/// <summary>
/// <see cref="PropertyItemDetailsInput"/> stands in for the Domain <see cref="Domain.Entities.PropertyItemDetails"/> on
/// the requests, so the two must not drift: a field on one and not the other would be dropped on a create, or cleared
/// by a save, which replaces every field.
/// </summary>
public sealed class PropertyItemDetailsInputTests
{
    [Fact]
    public void ItHasTheDomainRecordsFields_OfTheSameTypes()
    {
        static Dictionary<string, Type> Fields(Type type) => type
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.Name != "EqualityContract")
            .ToDictionary(p => p.Name, p => Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType);

        Assert.Equal(
            Fields(typeof(Domain.Entities.PropertyItemDetails)).OrderBy(f => f.Key),
            Fields(typeof(PropertyItemDetailsInput)).OrderBy(f => f.Key));
    }

    [Fact]
    public void ToDetails_KeepsEveryField()
    {
        var input = new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "13",
            IsIdentifiable = false,
            ArticleTypeCode = "A",
            Make = "Glock",
            Model = "19",
            SerialNumberState = PropertySerialStates.Known,
            SerialNumber = "ABC123",
            OwnerAppliedNumber = "OAN1",
            Color = "BLK",
            Size = "S",
            Description = "Pistol",
            GunTypeCode = "P",
            GunMakeCode = "GLK",
            Caliber = "9MM",
            BarrelLength = 4.0m,
            Finish = "Matte",
            Importer = "Imp",
        };
        var details = input.ToDetails();

        foreach (var property in typeof(PropertyItemDetailsInput).GetProperties()
                     .Where(p => p.Name != "EqualityContract"))
        {
            var expected = property.GetValue(input);
            var actual = typeof(Domain.Entities.PropertyItemDetails).GetProperty(property.Name)!.GetValue(details);
            Assert.True(Equals(expected, actual), $"{property.Name}: {expected} became {actual}");
        }
    }
}
