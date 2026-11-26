using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestArrest;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The NIBRS arrestee fields on an arrest (roadmap 1.2) follow the arrest's own edit rules, and the
/// incident link says whether the arrest is reported as the incident's arrestee.
/// </summary>
public sealed class ArrestNibrsArresteeTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly IModificationContext Officer = new UserModificationContext(UserId);

    private static Arrest Draft()
    {
        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow.AddDays(-1), "AR-2026-000001", null);
        arrest.ClearDomainEvents();
        return arrest;
    }

    private static Arrest Opened()
    {
        var arrest = Draft();
        arrest.Open(Officer, new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
        arrest.ClearDomainEvents();
        return arrest;
    }

    [Fact]
    public void ADraft_IsEditedWithoutALock_AndTheEventNamesTheChangedElements()
    {
        var arrest = Draft();

        arrest.UpdateNibrsArrestee(Details(), Officer);

        Assert.Equal("13A", arrest.NibrsArrestOffenseCode);
        Assert.Equal("01", arrest.NibrsArmedWith);
        var updated = Assert.IsType<ArrestNibrsArresteeUpdatedDomainEvent>(Assert.Single(arrest.DomainEvents));
        Assert.Contains("DE 45", updated.ChangedElements);
        Assert.DoesNotContain("30", string.Join(",", updated.ChangedElements));
    }

    [Fact]
    public void SavingTheSameValues_RaisesNoEvent()
    {
        var arrest = Draft();
        arrest.UpdateNibrsArrestee(Details(), Officer);
        arrest.ClearDomainEvents();

        arrest.UpdateNibrsArrestee(Details(), Officer);

        Assert.Empty(arrest.DomainEvents);
    }

    [Fact]
    public void AnOpenArrest_NeedsTheEditorsLock()
    {
        var arrest = Opened();

        var ex = Assert.Throws<DomainException>(() => arrest.UpdateNibrsArrestee(Details(), Officer));
        Assert.Equal("record.lock.required", ex.Code);

        arrest.AcquireLock(Officer, TimeSpan.FromMinutes(10));
        arrest.UpdateNibrsArrestee(Details(), Officer);
        Assert.Equal("O", arrest.NibrsTypeOfArrest);
    }

    [Fact]
    public void ImpossibleData_IsRefused_AndNothingChanges()
    {
        var arrest = Draft();

        Assert.Throws<DomainException>(() => arrest.UpdateNibrsArrestee(Details(offense: "09C"), Officer));

        Assert.Null(arrest.NibrsArrestOffenseCode);
        Assert.Empty(arrest.DomainEvents);
    }

    [Fact]
    public void ACitation_StoresNoTypeOfArrest()
    {
        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding", DateTime.UtcNow.AddDays(-1), "CT-2026-000001");
        citation.ClearDomainEvents();

        citation.UpdateNibrsArrestee(Details(type: null, offense: "90D"), Officer);

        Assert.Equal("90D", citation.NibrsArrestOffenseCode);
        Assert.Equal("S", NibrsArrestRecordKindOf(citation));
        Assert.IsType<CitationNibrsArresteeUpdatedDomainEvent>(Assert.Single(citation.DomainEvents));
    }

    [Fact]
    public void ALink_ReportsTheArrestAsArresteeByDefault_AndTheFlagIsAudited()
    {
        var link = new IncidentArrestLink(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), UserId);
        link.ClearDomainEvents();
        Assert.True(link.ReportAsArrestee);

        link.SetReportAsArrestee(false, UserId);
        link.SetReportAsArrestee(false, UserId);

        Assert.False(link.ReportAsArrestee);
        var changed = Assert.IsType<IncidentArrestLinkReportingChangedDomainEvent>(Assert.Single(link.DomainEvents));
        Assert.False(changed.ReportAsArrestee);
    }

    private static string NibrsArrestRecordKindOf(Citation citation) =>
        new Modules.Records.Domain.Common.Nibrs.NibrsArrestRecord(Modules.Records.Domain.Common.Nibrs.NibrsArrestSourceKind.Citation, citation.Id, 1, citation.CitationNum, null,
            DateTime.UtcNow, ArrestDate, true, citation.NibrsArrestee, [], [], null).TypeOfArrest!;
}
