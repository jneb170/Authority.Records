using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Tests.Entities.Evidence;

/// <summary>A reference to a recording another system holds (roadmap 1.11, D22): added, withdrawn with a reason, never edited.</summary>
public sealed class DigitalEvidenceReferenceTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Captured = Now.AddHours(-3);
    private static readonly Guid Officer = Guid.NewGuid();
    private const string Hash = "9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08";

    private static DigitalEvidenceReference Add(
        string id = "AX-1234", string system = "BodyWornCamera", string category = "Arrest", DateTime? captured = null, string? hash = null) =>
        DigitalEvidenceReference.Add(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), system, id, category, captured ?? Captured, hash, Officer, Now);

    private static string Refused(Action act) => Assert.Throws<DomainException>(act).Code;

    [Fact]
    public void Adding_one_keeps_what_was_given_and_its_event_says_neither_the_id_nor_the_hash()
    {
        var reference = Add(" AX-1234 ", " BodyWornCamera ", " Arrest ", hash: $" {Hash} ");

        Assert.Equal(("BodyWornCamera", "AX-1234", "Arrest", Captured), (reference.SystemCode, reference.ExternalId, reference.CategoryCode, reference.CapturedAtUtc));
        Assert.Equal(Hash.ToLowerInvariant(), reference.Sha256);
        Assert.Equal((Now, Officer, false), (reference.RecordedAtUtc, reference.RecordedByUserId, reference.IsWithdrawn));

        var added = Assert.IsType<DigitalEvidenceReferenceChangedDomainEvent>(Assert.Single(reference.DomainEvents));
        Assert.Equal((reference.Id, reference.IncidentId, DigitalEvidenceReferenceChanges.Added, "BodyWornCamera", "Arrest"),
            (added.ReferenceId, added.IncidentId, added.Change, added.SystemCode, added.CategoryCode));
        Assert.DoesNotContain("AX-1234", added.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Hash, added.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Withdrawing_one_needs_a_reason_keeps_the_row_and_happens_once()
    {
        var reference = Add();
        Assert.Equal("digital-evidence.reason", Refused(() => reference.Withdraw("   ", Officer, Now)));
        Assert.Equal("digital-evidence.reason", Refused(() => reference.Withdraw("oops", Officer, Now)));
        Assert.Equal("digital-evidence.reason", Refused(() => reference.Withdraw(new string('x', DigitalEvidenceReference.ReasonMaxLength + 1), Officer, Now)));
        Assert.False(reference.IsWithdrawn);

        var clerk = Guid.NewGuid();
        reference.Withdraw("  The wrong officer's camera ", clerk, Now.AddHours(1));
        Assert.Equal((true, Now.AddHours(1), clerk, "The wrong officer's camera"),
            (reference.IsWithdrawn, reference.WithdrawnAtUtc!.Value, reference.WithdrawnByUserId!.Value, reference.WithdrawalReason));
        Assert.Equal(("AX-1234", Officer), (reference.ExternalId, reference.RecordedByUserId));

        var withdrawn = Assert.IsType<DigitalEvidenceReferenceChangedDomainEvent>(reference.DomainEvents.Last());
        Assert.Equal(DigitalEvidenceReferenceChanges.Withdrawn, withdrawn.Change);
        Assert.DoesNotContain("wrong officer", withdrawn.ToString(), StringComparison.Ordinal);

        Assert.Equal("digital-evidence.withdrawn", Refused(() => reference.Withdraw("Once more, please", Officer, Now)));
        Assert.Equal("The wrong officer's camera", reference.WithdrawalReason);
    }

    [Fact]
    public void Nothing_on_it_can_be_changed_but_by_withdrawing_it()
    {
        var methods = typeof(DigitalEvidenceReference)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name);
        Assert.Equal([nameof(DigitalEvidenceReference.Withdraw)], methods);
        Assert.All(typeof(DigitalEvidenceReference).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly),
            p => Assert.False(p.SetMethod?.IsPublic ?? false, p.Name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("..")]
    [InlineData("-/.")]
    [InlineData("a\nb")]
    [InlineData("a\tb")]
    [InlineData("AX\uFFFE1")]
    [InlineData("AX\uFDD01")]
    [InlineData("a\0b")]
    [InlineData("clip\u202Egpj")]
    public void An_id_that_is_empty_holds_a_control_character_or_no_letter_or_digit_is_refused(string id) =>
        Assert.Equal("digital-evidence.external-id", Refused(() => Add(id)));

    [Fact]
    public void An_id_is_at_most_a_hundred_characters()
    {
        Assert.Equal(100, Add(new string('7', 100)).ExternalId.Length);
        Assert.Equal("digital-evidence.external-id", Refused(() => Add(new string('7', 101))));
    }

    [Theory]
    [InlineData("9f86")]
    [InlineData("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a0g")]
    [InlineData("sha256:9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08")]
    public void A_hash_is_sixty_four_hexadecimal_digits_or_none(string hash)
    {
        Assert.Equal("digital-evidence.sha256", Refused(() => Add(hash: hash)));
        Assert.Null(Add(hash: "  ").Sha256);
    }

    [Fact]
    public void It_was_captured_in_the_past_give_or_take_a_cameras_clock()
    {
        Assert.Equal(Now.AddMinutes(5), Add(captured: Now.AddMinutes(5)).CapturedAtUtc);
        Assert.Equal("digital-evidence.captured-at", Refused(() => Add(captured: Now.AddMinutes(6))));
        Assert.Equal("digital-evidence.captured-at", Refused(() => Add(captured: default(DateTime))));
    }

    [Fact]
    public void It_names_a_system_and_what_it_shows()
    {
        Assert.Equal("digital-evidence.system", Refused(() => Add(system: " ")));
        Assert.Equal("digital-evidence.category", Refused(() => Add(category: "")));
    }
}
