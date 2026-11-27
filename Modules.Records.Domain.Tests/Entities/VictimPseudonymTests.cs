using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>Victim pseudonyms (roadmap 1.19, D13; Texas: CCP ch. 58, read 2026-11-27).</summary>
public sealed class VictimPseudonymTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 26, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 11, 26);

    private static VictimPseudonym Record(
        string basis = VictimPseudonyms.SexOffense, string pseudonym = "A.B.", string? citation = null, IReadOnlyCollection<string>? allowed = null) =>
        VictimPseudonym.Record(Jurisdiction, Agency, Guid.NewGuid(), InvolvementOwnerTypes.Incident, Guid.NewGuid(), Guid.NewGuid(),
            pseudonym, basis, citation, new DateOnly(2026, 11, 20), Today, allowed ?? VictimPseudonyms.Texas, ["Rivera", "Ana"], User, Now);

    [Fact]
    public void A_pseudonym_is_recorded_with_its_basis_and_the_event_holds_no_name()
    {
        var pseudonym = Record();

        Assert.True(pseudonym.IsInForce);
        Assert.NotEqual(Guid.Empty, pseudonym.ContentVersion);
        var recorded = Assert.IsType<VictimPseudonymRecordedDomainEvent>(Assert.Single(pseudonym.DomainEvents));
        Assert.Equal(VictimPseudonyms.SexOffense, recorded.Basis);
        Assert.DoesNotContain(typeof(VictimPseudonymRecordedDomainEvent).GetProperties(), p => p.Name.Contains("Name") || p.Name == "Pseudonym");
    }

    [Theory]
    [InlineData(VictimPseudonyms.SexOffense, new[] { VictimPseudonyms.FormCopySent })]
    [InlineData(VictimPseudonyms.StalkingRecordingIndecentAssault, new[] { VictimPseudonyms.ProsecutorNotified, VictimPseudonyms.VictimGivenCopy })]
    [InlineData(VictimPseudonyms.FamilyViolence, new[] { VictimPseudonyms.ProsecutorNotified })]
    [InlineData(VictimPseudonyms.Trafficking, new[] { VictimPseudonyms.ProsecutorNotified })]
    public void Each_basis_brings_its_duties_until_they_are_recorded(string basis, string[] duties)
    {
        var pseudonym = Record(basis);
        Assert.Equal(duties, pseudonym.OutstandingDuties);

        pseudonym.RecordDuty(duties[0], new DateOnly(2026, 11, 21), "By e-mail to the ADA.", Today, User, Now);
        Assert.Equal(duties.Skip(1), pseudonym.OutstandingDuties);
    }

    [Fact]
    public void A_duty_of_another_basis_or_out_of_its_dates_is_refused()
    {
        var pseudonym = Record(VictimPseudonyms.SexOffense);

        Assert.Equal("pseudonym.duty", Assert.Throws<DomainException>(() =>
            pseudonym.RecordDuty(VictimPseudonyms.VictimGivenCopy, Today, null, Today, User, Now)).Code);
        Assert.Equal("pseudonym.date", Assert.Throws<DomainException>(() =>
            pseudonym.RecordDuty(VictimPseudonyms.FormCopySent, new DateOnly(2026, 11, 19), null, Today, User, Now)).Code);
        Assert.Equal("pseudonym.date", Assert.Throws<DomainException>(() =>
            pseudonym.RecordDuty(VictimPseudonyms.FormCopySent, Today.AddDays(1), null, Today, User, Now)).Code);
    }

    [Fact]
    public void The_pseudonym_cannot_be_the_victims_own_name_and_the_basis_must_be_the_states()
    {
        Assert.Equal("pseudonym.same-as-name", Assert.Throws<DomainException>(() => Record(pseudonym: " rivera ")).Code);
        Assert.Equal("pseudonym.basis", Assert.Throws<DomainException>(() =>
            Record(VictimPseudonyms.StateLaw, allowed: VictimPseudonyms.Texas)).Code);
        Assert.Equal("pseudonym.citation", Assert.Throws<DomainException>(() =>
            Record(VictimPseudonyms.StateLaw, allowed: [VictimPseudonyms.StateLaw])).Code);

        var elsewhere = Record(VictimPseudonyms.StateLaw, citation: "21 O.S. 142A-3", allowed: [VictimPseudonyms.StateLaw]);
        Assert.Equal("21 O.S. 142A-3", elsewhere.BasisCitation);
        Assert.Empty(elsewhere.OutstandingDuties);
    }

    [Fact]
    public void A_withdrawn_pseudonym_is_kept_and_has_no_outstanding_duties()
    {
        var pseudonym = Record(VictimPseudonyms.FamilyViolence);
        pseudonym.Withdraw("Recorded on the wrong person.", User, Now);

        Assert.False(pseudonym.IsInForce);
        Assert.Empty(pseudonym.OutstandingDuties);
        Assert.Equal("pseudonym.withdrawn", Assert.Throws<DomainException>(() => pseudonym.Withdraw("again", User, Now)).Code);
        Assert.Equal("pseudonym.withdrawn", Assert.Throws<DomainException>(() =>
            pseudonym.RecordDuty(VictimPseudonyms.ProsecutorNotified, Today, null, Today, User, Now)).Code);
    }

    [Theory]
    [InlineData("Ana Rivera")]
    [InlineData("Rivera, Ana")]
    [InlineData("Ms. Rivera")]
    [InlineData("ANA R.")]
    [InlineData("Lucía")] // the middle name, accents aside
    [InlineData("Nana Pérez")] // an alias's last name
    [InlineData("AnaRivera")] // written without its space
    public void A_pseudonym_cannot_be_or_contain_a_recorded_name(string pseudonym)
    {
        var error = Assert.Throws<DomainException>(() =>
            VictimPseudonym.Record(Jurisdiction, Agency, Guid.NewGuid(), InvolvementOwnerTypes.Incident, Guid.NewGuid(), Guid.NewGuid(),
                pseudonym, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20), Today, VictimPseudonyms.Texas,
                ["Rivera", "Ana", "Lucia", "Perez", "Ana Rivera"], User, Now)); // the handler adds the full names
        Assert.Equal("pseudonym.same-as-name", error.Code);
    }

    [Fact]
    public void Initials_pass_and_a_pseudonym_with_no_name_to_check_against_is_refused()
    {
        Assert.Equal("A.R.", Record(pseudonym: "A.R.").Pseudonym);

        var error = Assert.Throws<DomainException>(() =>
            VictimPseudonym.Record(Jurisdiction, Agency, Guid.NewGuid(), InvolvementOwnerTypes.Incident, Guid.NewGuid(), Guid.NewGuid(),
                "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20), Today, VictimPseudonyms.Texas, [null, " "], User, Now));
        Assert.Equal("pseudonym.no-name", error.Code);
    }

    [Fact]
    public void Only_the_roles_that_are_not_an_offenders_take_a_pseudonym()
    {
        Assert.Contains("Victim", VictimPseudonyms.NonOffenderRoles);
        Assert.Contains("ReportingParty", VictimPseudonyms.NonOffenderRoles);
        Assert.DoesNotContain("Involved", VictimPseudonyms.NonOffenderRoles); // mentioned, not a victim's role
        Assert.DoesNotContain("Suspect", VictimPseudonyms.NonOffenderRoles);
        Assert.DoesNotContain("PersonOfInterest", VictimPseudonyms.NonOffenderRoles); // an agency's own role
    }
}
