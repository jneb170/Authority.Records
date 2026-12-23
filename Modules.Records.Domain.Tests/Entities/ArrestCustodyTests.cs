using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>What became of an arrested person (post-MVP item 5, D11 and D12): one answer, and the fields it takes.</summary>
public sealed class ArrestCustodyTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Arrested = new(2026, 6, 15, 4, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = Arrested.AddDays(3);
    private readonly ArrestCustody _record = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    private bool Set(ArrestCustodyEntry entry) => _record.Set(entry, Arrested, Now, User);

    private string Refused(ArrestCustodyEntry entry)
    {
        var version = _record.CustodyVersion;
        var refused = Assert.Throws<DomainException>(() => Set(entry));
        Assert.StartsWith(ArrestCustody.CodePrefix, refused.Code);
        Assert.Equal(version, _record.CustodyVersion);
        return refused.Code![ArrestCustody.CodePrefix.Length..];
    }

    /// <summary>A value for every field, so that each answer can be asked for what it does not take.</summary>
    private static readonly Dictionary<string, Func<ArrestCustodyEntry, ArrestCustodyEntry>> Given = new()
    {
        [ArrestCustodyFields.Facility] = e => e with { FacilityId = Guid.NewGuid() },
        [ArrestCustodyFields.Place] = e => e with { PlaceName = "Medical City" },
        [ArrestCustodyFields.BookedAt] = e => e with { BookedAtUtc = Arrested.AddHours(1) },
        [ArrestCustodyFields.MedicalReleaseAt] = e => e with { MedicalReleaseAtUtc = Arrested.AddHours(2) },
        [ArrestCustodyFields.MagistrateAt] = e => e with { MagistrateAtUtc = Arrested.AddHours(3) },
        [ArrestCustodyFields.MagistrateName] = e => e with { MagistrateAtUtc = Arrested.AddHours(3), MagistrateName = "Hon. Ortiz" },
        [ArrestCustodyFields.ProbableCauseAt] = e => e with { ProbableCauseAtUtc = Arrested.AddHours(3) },
        [ArrestCustodyFields.ReleasedAt] = e => e with { ReleasedAtUtc = Arrested.AddHours(5) },
        [ArrestCustodyFields.ReleaseMethod] = e => e with { ReleasedAtUtc = Arrested.AddHours(5), ReleaseMethodId = Guid.NewGuid() },
        [ArrestCustodyFields.Affidavit] = e => e with { AffidavitWritten = true },
        [ArrestCustodyFields.ForeignNational] = e => e with { ForeignNational = true },
        [ArrestCustodyFields.Country] = e => e with { ForeignNational = true, CountryId = Guid.NewGuid() },
        [ArrestCustodyFields.ConsularRightsAt] = e => e with { ForeignNational = true, ConsularRightsAtUtc = Arrested.AddHours(1) },
        [ArrestCustodyFields.ConsulateToldAt] = e => e with { ForeignNational = true, ConsulateToldAtUtc = Arrested.AddHours(1) },
    };

    public static TheoryData<string> Answers => [.. ArrestCustodyAnswers.All.Select(a => a.Code)];

    [Theory]
    [MemberData(nameof(Answers))]
    public void Each_answer_takes_its_own_fields_and_refuses_the_others(string answer)
    {
        foreach (var (field, give) in Given)
        {
            var record = new ArrestCustody(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var entry = give(new ArrestCustodyEntry(answer));
            if (ArrestCustodyAnswers.FieldsOf(answer).Contains(field) || ArrestCustodyFields.Always.Contains(field))
                Assert.True(record.Set(entry, Arrested, Now, User), $"{answer} takes {field}");
            else
                Assert.StartsWith(ArrestCustody.CodePrefix, Assert.Throws<DomainException>(() => record.Set(entry, Arrested, Now, User)).Code);
        }
        // Every field a screen can be told to ask is one a save can give.
        Assert.Empty(ArrestCustodyAnswers.FieldsOf(answer).Except(Given.Keys));
    }

    [Fact]
    public void A_person_cited_and_released_has_no_jail_and_no_magistrate()
    {
        Assert.Equal(ArrestCustodyFields.Facility, Refused(new(ArrestCustodyAnswers.CitedAndReleased, FacilityId: Guid.NewGuid())));
        Assert.Equal(ArrestCustodyFields.MagistrateAt, Refused(new(ArrestCustodyAnswers.CitedAndReleased, MagistrateAtUtc: Arrested.AddHours(1))));
        Assert.True(Set(new(ArrestCustodyAnswers.CitedAndReleased, ReleasedAtUtc: Arrested.AddMinutes(20))));
    }

    [Fact]
    public void The_record_says_where_the_person_went_or_says_nothing()
    {
        Assert.Equal(ArrestCustodyFields.Answer, Refused(new(AffidavitWritten: true)));
        Assert.Equal(ArrestCustodyFields.Answer, Refused(new("Prison")));
        Assert.False(Set(new()));

        Assert.True(Set(new(ArrestCustodyAnswers.Jail, BookedAtUtc: Arrested.AddHours(1), MagistrateAtUtc: Arrested.AddHours(9), MagistrateName: "  Hon. Ortiz ")));
        Assert.Equal("Hon. Ortiz", _record.MagistrateName);
        // Taking the answer back takes the rest with it, all of it given up at once.
        Assert.Equal(ArrestCustodyFields.Answer, Refused(new(BookedAtUtc: Arrested.AddHours(1))));
        Assert.True(Set(new()));
        Assert.Equal(ArrestCustodyEntry.Empty, _record.Entry);
    }

    [Fact]
    public void A_time_is_not_before_the_arrest_nor_in_the_future()
    {
        Assert.Equal(ArrestCustodyFields.BookedAt, Refused(new(ArrestCustodyAnswers.Jail, BookedAtUtc: Arrested.AddMinutes(-1))));
        Assert.Equal(ArrestCustodyFields.ReleasedAt, Refused(new(ArrestCustodyAnswers.Jail, ReleasedAtUtc: Now.AddMinutes(1))));
        Assert.Equal(ArrestCustodyFields.ReleasedAt,
            Refused(new(ArrestCustodyAnswers.Jail, BookedAtUtc: Arrested.AddHours(2), ReleasedAtUtc: Arrested.AddHours(1))));
        Assert.True(Set(new(ArrestCustodyAnswers.Jail, BookedAtUtc: Arrested, ReleasedAtUtc: Now)));
    }

    [Fact]
    public void Only_a_finding_of_probable_cause_can_be_older_than_the_arrest_as_on_a_warrant()
    {
        var before = Arrested.AddMinutes(-1);
        Assert.Equal(ArrestCustodyFields.MedicalReleaseAt, Refused(new(ArrestCustodyAnswers.Jail, MedicalReleaseAtUtc: before)));
        Assert.Equal(ArrestCustodyFields.MagistrateAt, Refused(new(ArrestCustodyAnswers.Jail, MagistrateAtUtc: before)));
        Assert.Equal(ArrestCustodyFields.ReleasedAt, Refused(new(ArrestCustodyAnswers.Jail, ReleasedAtUtc: before)));
        Assert.Equal(ArrestCustodyFields.ConsularRightsAt, Refused(new(ArrestCustodyAnswers.Jail, ForeignNational: true, ConsularRightsAtUtc: before)));
        Assert.Equal(ArrestCustodyFields.ConsulateToldAt, Refused(new(ArrestCustodyAnswers.Jail, ForeignNational: true, ConsulateToldAtUtc: before)));
        Assert.Equal(ArrestCustodyFields.ProbableCauseAt, Refused(new(ArrestCustodyAnswers.Jail, ProbableCauseAtUtc: Now.AddMinutes(1))));

        Assert.True(Set(new(ArrestCustodyAnswers.Jail, ProbableCauseAtUtc: Arrested.AddDays(-20))));
    }

    [Fact]
    public void A_time_already_saved_is_not_measured_again_when_the_arrests_own_time_was_corrected()
    {
        var entry = new ArrestCustodyEntry(ArrestCustodyAnswers.Jail, BookedAtUtc: Arrested.AddHours(1));
        Assert.True(Set(entry));

        Assert.True(_record.Set(entry with { AffidavitWritten = true }, Arrested.AddHours(2), Now, User));
        Assert.Throws<DomainException>(() => _record.Set(entry with { BookedAtUtc = Arrested.AddMinutes(90) }, Arrested.AddHours(2), Now, User));
    }

    [Fact]
    public void A_name_needs_its_time_and_a_way_of_release_needs_a_release()
    {
        Assert.Equal(ArrestCustodyFields.MagistrateAt, Refused(new(ArrestCustodyAnswers.Jail, MagistrateName: "Hon. Ortiz")));
        Assert.Equal(ArrestCustodyFields.ReleasedAt, Refused(new(ArrestCustodyAnswers.Jail, ReleaseMethodId: Guid.NewGuid())));
        Assert.Equal(ArrestCustodyFields.MagistrateName,
            Refused(new(ArrestCustodyAnswers.Jail, MagistrateAtUtc: Arrested.AddHours(1), MagistrateName: new string('x', ArrestCustody.MaxMagistrateNameLength + 1))));
        Assert.Equal(ArrestCustodyFields.Place, Refused(new(ArrestCustodyAnswers.Hospital, PlaceName: new string('x', ArrestCustody.MaxPlaceLength + 1))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void The_consulate_is_asked_about_for_a_foreign_national_only(bool? foreign)
    {
        Assert.Equal(ArrestCustodyFields.Country, Refused(new(ArrestCustodyAnswers.Jail, ForeignNational: foreign, CountryId: Guid.NewGuid())));
        Assert.Equal(ArrestCustodyFields.ConsularRightsAt, Refused(new(ArrestCustodyAnswers.Jail, ForeignNational: foreign, ConsularRightsAtUtc: Arrested)));
        Assert.Equal(ArrestCustodyFields.ConsulateToldAt, Refused(new(ArrestCustodyAnswers.Jail, ForeignNational: foreign, ConsulateToldAtUtc: Arrested)));
    }

    [Fact]
    public void A_change_is_told_with_the_old_and_the_new_answer_and_which_parts_changed_but_not_what_they_say()
    {
        Assert.True(Set(new(ArrestCustodyAnswers.Hospital, PlaceName: "Medical City")));
        _record.ClearDomainEvents();
        var version = _record.CustodyVersion;

        var facility = Guid.NewGuid();
        Assert.True(Set(new(ArrestCustodyAnswers.Jail, facility, ForeignNational: true, CountryId: Guid.NewGuid())));

        Assert.NotEqual(version, _record.CustodyVersion);
        var told = Assert.IsType<ArrestCustodyUpdatedDomainEvent>(Assert.Single(_record.DomainEvents));
        Assert.Equal((ArrestCustodyAnswers.Hospital, ArrestCustodyAnswers.Jail, User), (told.PreviousAnswer, told.Answer, told.UserId));
        Assert.Equal(["Where the person went", "Jail", "Hospital or agency", "Nationality and consulate"], told.ChangedFields);

        // Saving what is there says nothing and keeps the version.
        _record.ClearDomainEvents();
        version = _record.CustodyVersion;
        Assert.False(Set(_record.Entry));
        Assert.Empty(_record.DomainEvents);
        Assert.Equal(version, _record.CustodyVersion);
    }

    [Fact]
    public void A_change_does_not_tell_whether_the_person_is_a_foreign_national()
    {
        IReadOnlyList<string> Told(ArrestCustodyEntry entry)
        {
            _record.ClearDomainEvents();
            Assert.True(Set(entry));
            return Assert.IsType<ArrestCustodyUpdatedDomainEvent>(Assert.Single(_record.DomainEvents)).ChangedFields;
        }
        Assert.True(Set(new(ArrestCustodyAnswers.Jail)));

        var no = Told(new(ArrestCustodyAnswers.Jail, ForeignNational: false));
        var yes = Told(new(ArrestCustodyAnswers.Jail, ForeignNational: true, CountryId: Guid.NewGuid(), ConsularRightsAtUtc: Arrested, ConsulateToldAtUtc: Arrested));

        Assert.Equal(["Nationality and consulate"], no);
        Assert.Equal(no, yes);
    }

    private sealed record ScreenAnswer(string Code, string Label, List<string> Fields);

    private sealed record JuvenileScreen(List<ScreenAnswer> Answers, List<string> AlwaysAsked);

    /// <summary>
    /// The new-arrest form lists the answers itself (<c>custodyForm.ts</c>), since it has no arrest to read them from. Its tests and this one
    /// read the same file. CI skips this one on a PR that changes only <c>web/</c>, so such a PR runs it locally (test-affected.py picks it).
    /// </summary>
    [Fact]
    public void The_screens_tests_have_the_answers_and_what_each_asks()
    {
        var screen = ScreenFile<List<ScreenAnswer>>("custodyAnswers.json");
        Assert.Equal(ArrestCustodyAnswers.All, screen.Select(a => (a.Code, a.Label)));
        Assert.All(screen, a => Assert.Equal(ArrestCustodyAnswers.FieldsOf(a.Code), a.Fields));

        var juvenile = ScreenFile<JuvenileScreen>("juvenileCustodyAnswers.json");
        Assert.Equal(ArrestCustodyAnswers.ForJuvenile, juvenile.Answers.Select(a => (a.Code, a.Label)));
        Assert.All(juvenile.Answers, a => Assert.Equal(ArrestCustodyAnswers.FieldsOf(a.Code, juvenile: true), a.Fields));
        Assert.Equal(ArrestCustodyFields.AlwaysFor(juvenile: true), juvenile.AlwaysAsked);
    }

    private static T ScreenFile<T>(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Authority.Records.sln")))
            root = root.Parent;
        return System.Text.Json.JsonSerializer.Deserialize<T>(
            File.ReadAllText(Path.Combine(root!.FullName, "web", "src", "features", "arrests", name)),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
    }

    [Fact]
    public void A_save_from_an_older_record_is_refused()
    {
        ArrestCustody.EnsureVersion(null, null);
        Assert.Throws<RecordVersionConflictException>(() => ArrestCustody.EnsureVersion(null, Guid.NewGuid()));
        Assert.True(Set(new(ArrestCustodyAnswers.Jail)));
        ArrestCustody.EnsureVersion(_record, _record.CustodyVersion);
        Assert.Throws<RecordVersionConflictException>(() => ArrestCustody.EnsureVersion(_record, null));
    }
}
