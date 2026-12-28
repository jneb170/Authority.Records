using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>The custody record of a person taken into custody as a juvenile (post-MVP item 6, D3 to D8): its answers, and what is asked of it alone.</summary>
public sealed class JuvenileCustodyTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Arrested = new(2026, 6, 15, 4, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = Arrested.AddDays(3);
    private readonly ArrestCustody _record = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    private static ArrestCustodyEntry AtTheOffice(JuvenileCustodyEntry? juvenile = null) => new(ArrestCustodyAnswers.ProcessingOffice, Juvenile: juvenile);
    private static ArrestCustodyEntry Home(JuvenileCustodyEntry juvenile) =>
        new(ArrestCustodyAnswers.ReleasedToAdult, ReleasedAtUtc: Arrested.AddHours(5), Juvenile: juvenile);

    private bool Set(ArrestCustodyEntry entry, bool juvenile = true) => _record.Set(entry, Arrested, Now, User, juvenile);

    private string Refused(ArrestCustodyEntry entry, bool juvenile = true)
    {
        var version = _record.CustodyVersion;
        var refused = Assert.Throws<DomainException>(() => Set(entry, juvenile));
        Assert.Equal(version, _record.CustodyVersion);
        return refused.Code![ArrestCustody.CodePrefix.Length..];
    }

    /// <summary>A value for every part of a juvenile's own, with what it needs beside it.</summary>
    private static readonly Dictionary<string, Func<ArrestCustodyEntry, ArrestCustodyEntry>> Given = new()
    {
        [ArrestCustodyFields.ReleasedToName] = e => e with { ReleasedAtUtc = Arrested.AddHours(5), Juvenile = new(ReleasedToName: "Pat Doe") },
        [ArrestCustodyFields.ReleasedToRelation] = e => e with { ReleasedAtUtc = Arrested.AddHours(5), Juvenile = new(ReleasedToRelation: JuvenileAdults.OtherAdult) },
        [ArrestCustodyFields.ReturnPromised] = e => e with { Juvenile = new(ReturnPromised: false) },
        [ArrestCustodyFields.JuvenileFacility] = e => e with { Juvenile = new(FacilityId: Guid.NewGuid()) },
        [ArrestCustodyFields.ProcessingOffice] = e => e with { Juvenile = new(ProcessingOfficeId: Guid.NewGuid()) },
        [ArrestCustodyFields.ProcessingInAt] = e => e with { Juvenile = new(ProcessingInAtUtc: Arrested.AddHours(1)) },
        [ArrestCustodyFields.ProcessingOutAt] = e => e with { Juvenile = new(ProcessingInAtUtc: Arrested.AddHours(1), ProcessingOutAtUtc: Arrested.AddHours(2)) },
        [ArrestCustodyFields.ParentName] = e => e with { Juvenile = new(ParentName: "Pat Doe") },
        [ArrestCustodyFields.ParentRelation] = e => e with { Juvenile = new(ParentRelation: JuvenileAdults.Guardian) },
        [ArrestCustodyFields.ParentToldAt] = e => e with { Juvenile = new(ParentToldAtUtc: Arrested.AddHours(1)) },
        [ArrestCustodyFields.ParentNote] = e => e with { Juvenile = new(ParentNote: "Two calls, no answer.") },
        [ArrestCustodyFields.CourtOfficeToldAt] = e => e with { Juvenile = new(CourtOfficeToldAtUtc: Arrested.AddHours(1)) },
        [ArrestCustodyFields.StatementWarnedAt] = e => e with { Juvenile = new(StatementWarnedAtUtc: Arrested.AddHours(1)) },
        [ArrestCustodyFields.StatementWarnedBy] = e => e with { Juvenile = new(StatementWarnedAtUtc: Arrested.AddHours(1), StatementWarnedBy: "Hon. Ortiz") },
        [ArrestCustodyFields.CaseHandling] = e => e with { Juvenile = new(CaseHandling: JuvenileCaseHandlings.Informal, CaseHandledAtUtc: Arrested.AddDays(1)) },
        [ArrestCustodyFields.CaseHandledAt] = e => e with { Juvenile = new(CaseHandling: JuvenileCaseHandlings.Referred, CaseHandledAtUtc: Arrested.AddDays(1)) },
    };

    public static TheoryData<string> Answers => [.. ArrestCustodyAnswers.ForJuvenile.Select(a => a.Code)];

    [Theory]
    [MemberData(nameof(Answers))]
    public void Each_answer_takes_its_own_parts_and_refuses_the_others(string answer)
    {
        Assert.Empty(ArrestCustodyFields.OfJuvenile.Except(Given.Keys));
        foreach (var (field, give) in Given)
        {
            var record = new ArrestCustody(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var entry = give(new ArrestCustodyEntry(answer));
            // Leaving the office needs somewhere to have gone, and a release somebody to be released to.
            var taken = (ArrestCustodyAnswers.FieldsOf(answer, juvenile: true).Contains(field) || ArrestCustodyFields.AlwaysOfJuvenile.Contains(field))
                && !(answer == ArrestCustodyAnswers.ProcessingOffice && field == ArrestCustodyFields.ProcessingOutAt);
            if (taken)
                Assert.True(record.Set(entry, Arrested, Now, User, juvenile: true), $"{answer} takes {field}");
            else
                Assert.StartsWith(ArrestCustody.CodePrefix, Assert.Throws<DomainException>(() => record.Set(entry, Arrested, Now, User, juvenile: true)).Code);
        }
    }

    [Fact]
    public void A_juvenile_is_never_newly_recorded_at_an_adults_place_nor_an_adult_at_a_juveniles()
    {
        foreach (var adults in new[] { ArrestCustodyAnswers.Jail, ArrestCustodyAnswers.ReleasedWithoutCharges })
            Assert.Equal(ArrestCustodyFields.Answer, Refused(new(adults)));
        foreach (var juveniles in new[] { ArrestCustodyAnswers.ProcessingOffice, ArrestCustodyAnswers.ReleasedToAdult, ArrestCustodyAnswers.JuvenileFacility, ArrestCustodyAnswers.School })
            Assert.Equal(ArrestCustodyFields.Answer, Refused(new(juveniles), juvenile: false));
        foreach (var (field, give) in Given.Where(g => g.Key is not (ArrestCustodyFields.ReleasedToName or ArrestCustodyFields.ReleasedToRelation)))
            Assert.Contains(Refused(give(new(ArrestCustodyAnswers.Hospital)), juvenile: false), ArrestCustodyFields.OfJuvenile);
    }

    [Fact]
    public void A_record_made_before_a_date_was_corrected_can_still_be_saved_and_put_right()
    {
        // Recorded as an adult in jail; the date of birth turns out to be a juvenile's.
        Guid jail = Guid.NewGuid();
        ArrestCustodyEntry jailed = new(ArrestCustodyAnswers.Jail, FacilityId: jail);
        Assert.True(Set(jailed, juvenile: false));
        Assert.True(Set(jailed with { Juvenile = new(ParentToldAtUtc: Arrested.AddHours(1)) }));
        Assert.True(Set(new(ArrestCustodyAnswers.JuvenileFacility, Juvenile: new(ParentToldAtUtc: Arrested.AddHours(1), FacilityId: Guid.NewGuid()))));

        // And the other way round: what was asked under every answer stays until somebody clears it, and nothing is added to it.
        var kept = _record.Entry.Juvenile!.Under(ArrestCustodyAnswers.Jail);
        Assert.Null(kept.FacilityId);
        Assert.True(Set(jailed with { Juvenile = kept }, juvenile: false));
        Assert.Equal(ArrestCustodyFields.ParentName, Refused(jailed with { Juvenile = kept with { ParentName = "Pat Doe" } }, juvenile: false));
        Assert.True(Set(jailed, juvenile: false));
        Assert.Null(_record.Entry.Juvenile);
    }

    /// <summary>A juvenile's own answer that stands on what proved to be an adult's arrest takes no more of a juvenile's parts either.</summary>
    [Fact]
    public void A_juveniles_answer_that_stands_on_an_adults_arrest_takes_no_part_that_is_a_juveniles_only()
    {
        ArrestCustodyEntry home = new(ArrestCustodyAnswers.ReleasedToAdult, ReleasedAtUtc: Arrested.AddHours(3), Juvenile: new(ReleasedToRelation: JuvenileAdults.Parent));
        Assert.True(Set(home));
        Assert.Equal(ArrestCustodyFields.ReleasedToName, Refused(home with { Juvenile = home.Juvenile! with { ReleasedToName = "Pat Doe" } }, juvenile: false));
        Assert.Equal(ArrestCustodyFields.ReleasedToRelation, Refused(home with { Juvenile = new(ReleasedToRelation: JuvenileAdults.OtherAdult) }, juvenile: false));
        Assert.Equal(ArrestCustodyFields.ReturnPromised, Refused(home with { Juvenile = home.Juvenile! with { ReturnPromised = true } }, juvenile: false));
        // What is there stands, a time that an adult's answers have too can be put right, and the rest can be cleared.
        Assert.True(Set(home with { ReleasedAtUtc = Arrested.AddHours(4) }, juvenile: false));
        Assert.True(Set(home with { Juvenile = null }, juvenile: false));

        var detained = new ArrestCustody(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Assert.True(detained.Set(new(ArrestCustodyAnswers.JuvenileFacility), Arrested, Now, User, juvenile: true));
        Assert.Equal(ArrestCustody.CodePrefix + ArrestCustodyFields.JuvenileFacility, Assert.Throws<DomainException>(() =>
            detained.Set(new(ArrestCustodyAnswers.JuvenileFacility, Juvenile: new(FacilityId: Guid.NewGuid())), Arrested, Now, User)).Code);
        Assert.Empty(ArrestCustodyAnswers.All.SelectMany(a => ArrestCustodyAnswers.FieldsOf(a.Code)).Intersect(ArrestCustodyFields.OfJuvenile));
    }

    [Fact]
    public void Parts_that_belong_together_are_asked_for_together()
    {
        Assert.Equal(ArrestCustodyFields.ReleasedAt, Refused(new(ArrestCustodyAnswers.ReleasedToAdult, Juvenile: new(ReleasedToName: "Pat Doe"))));
        Assert.Equal(ArrestCustodyFields.StatementWarnedAt, Refused(AtTheOffice(new(StatementWarnedBy: "Hon. Ortiz"))));
        Assert.Equal(ArrestCustodyFields.CaseHandledAt, Refused(AtTheOffice(new(CaseHandling: JuvenileCaseHandlings.Referred))));
        Assert.Equal(ArrestCustodyFields.CaseHandling, Refused(AtTheOffice(new(CaseHandledAtUtc: Arrested.AddHours(1)))));
        Assert.Equal(ArrestCustodyFields.ProcessingInAt, Refused(Home(new(ProcessingOutAtUtc: Arrested.AddHours(1)))));
        // They left it, so they are somewhere else.
        Assert.Equal(ArrestCustodyFields.Answer, Refused(AtTheOffice(new(ProcessingInAtUtc: Arrested.AddHours(1), ProcessingOutAtUtc: Arrested.AddHours(2)))));
    }

    [Fact]
    public void Times_are_after_the_arrest_not_in_the_future_and_in_order()
    {
        foreach (var field in new[]
            {
                ArrestCustodyFields.ProcessingInAt, ArrestCustodyFields.ParentToldAt, ArrestCustodyFields.CourtOfficeToldAt, ArrestCustodyFields.StatementWarnedAt,
                ArrestCustodyFields.CaseHandledAt,
            })
            foreach (var at in new[] { Arrested.AddMinutes(-1), Now.AddMinutes(1) })
                Assert.Equal(field, Refused(AtTheOffice(field switch
                {
                    ArrestCustodyFields.ProcessingInAt => new(ProcessingInAtUtc: at),
                    ArrestCustodyFields.ParentToldAt => new(ParentToldAtUtc: at),
                    ArrestCustodyFields.CourtOfficeToldAt => new(CourtOfficeToldAtUtc: at),
                    ArrestCustodyFields.StatementWarnedAt => new(StatementWarnedAtUtc: at),
                    _ => new(CaseHandling: JuvenileCaseHandlings.Referred, CaseHandledAtUtc: at),
                })));
        Assert.Equal(ArrestCustodyFields.ProcessingOutAt, Refused(Home(new(ProcessingInAtUtc: Arrested.AddHours(2), ProcessingOutAtUtc: Arrested.AddHours(1)))));
        Assert.Equal(ArrestCustodyFields.ReleasedAt, Refused(Home(new(ProcessingInAtUtc: Arrested.AddHours(6)))));
        Assert.True(Set(Home(new(ProcessingInAtUtc: Arrested.AddHours(1), ProcessingOutAtUtc: Arrested.AddHours(5)))));
    }

    [Fact]
    public void Only_a_parent_a_guardian_or_the_adult_they_live_with_is_the_one_told_and_typed_text_has_its_limit()
    {
        Assert.Equal(ArrestCustodyFields.ParentRelation, Refused(AtTheOffice(new(ParentRelation: JuvenileAdults.OtherAdult))));
        Assert.Equal(ArrestCustodyFields.ReleasedToRelation, Refused(Home(new(ReleasedToRelation: "Neighbor"))));
        Assert.Equal(ArrestCustodyFields.CaseHandling, Refused(AtTheOffice(new(CaseHandling: "Dropped", CaseHandledAtUtc: Arrested.AddHours(1)))));
        Assert.Equal(ArrestCustodyFields.ParentName, Refused(AtTheOffice(new(ParentName: new string('x', ArrestCustody.MaxAdultNameLength + 1)))));
        Assert.Equal(ArrestCustodyFields.ParentNote, Refused(AtTheOffice(new(ParentNote: new string('x', ArrestCustody.MaxParentNoteLength + 1)))));
        Assert.Equal(ArrestCustodyFields.ReleasedToName, Refused(Home(new(ReleasedToName: new string('x', ArrestCustody.MaxAdultNameLength + 1)))));
        Assert.Equal(ArrestCustodyFields.StatementWarnedBy,
            Refused(AtTheOffice(new(StatementWarnedAtUtc: Arrested.AddHours(1), StatementWarnedBy: new string('x', ArrestCustody.MaxMagistrateNameLength + 1)))));
    }

    [Fact]
    public void The_event_says_which_parts_changed_and_no_name()
    {
        Assert.True(Set(Home(new(ParentName: " Pat Doe ", ParentNote: "Met at the door.", ReleasedToName: "Pat Doe", ReleasedToRelation: JuvenileAdults.Parent, ReturnPromised: true))));
        Assert.Equal("Pat Doe", _record.ParentName);
        var raised = Assert.IsType<ArrestCustodyUpdatedDomainEvent>(Assert.Single(_record.DomainEvents));
        Assert.Contains("Parent or guardian", raised.ChangedFields);
        Assert.DoesNotContain("Pat", string.Join("|", raised.ChangedFields));
        // Blank parts are no parts.
        Assert.False(Set(Home(_record.Entry.Juvenile! with { StatementWarnedBy = "  " })));
        // Taking the answer back takes these with it.
        Assert.Equal(ArrestCustodyFields.Answer, Refused(ArrestCustodyEntry.Empty with { Juvenile = new(ParentName: "Pat Doe") }));
        Assert.True(Set(ArrestCustodyEntry.Empty));
        Assert.Null(_record.Entry.Juvenile);
    }
}
