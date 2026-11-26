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
