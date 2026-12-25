using System.Reflection;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// Which rows say how many reports the agency sends the state (<see cref="AuditLogStateReports"/>), held to the events and requests there are. A new one that
/// tells it fails here until it is on one of the lists there.
/// </summary>
public sealed class StateReportRowTests
{
    private static readonly string[] OfTheStateReports = [Permissions.NibrsReport, Permissions.NibrsSubmit];

    /// <summary>A list that is of the submissions, not of the reports in them.</summary>
    private static readonly string[] CountsNoReport = [nameof(GetNibrsSubmissionsQuery)];

    private static IEnumerable<(Type Type, AuditKind Kind)> Requests() =>
        from type in typeof(GetNibrsSubmissionsQuery).Assembly.GetTypes()
        where type.GetCustomAttributes<RequiresPermissionAttribute>().Any(p => OfTheStateReports.Contains(p.Permission))
        select (type, type.GetCustomAttribute<AuditedAttribute>()!.Kind);

    [Fact]
    public void Every_change_that_is_written_for_one_report_is_left_out()
    {
        var ofOne = typeof(DomainEvent).Assembly.GetTypes()
            .Where(t => typeof(IDomainEvent).IsAssignableFrom(t) && !t.IsAbstract)
            .Where(t => t.GetProperties().Any(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) == typeof(NibrsReportSourceKind)))
            .Select(AuditEventTypeFormatter.FromType);

        Assert.Equal(ofOne.Order(StringComparer.Ordinal), AuditLogStateReports.OneForEachReport.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_request_whose_row_counts_reports_has_its_text_withheld()
    {
        AuditKind[] counted = [AuditKind.List, AuditKind.Search, AuditKind.Export, AuditKind.Print, AuditKind.Report];
        // A command's row counts the records that it was asked for.
        var several = (Type t) => t.GetProperties().Any(p => p.PropertyType == typeof(IReadOnlyList<NibrsReportSource>));
        var requests = Requests().Where(r => counted.Contains(r.Kind) || several(r.Type)).Select(r => r.Type.Name).Except(CountsNoReport);

        Assert.Equal(requests.Order(StringComparer.Ordinal), AuditLogStateReports.OfManyReports.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_list_of_reports_is_left_out()
    {
        var lists = Requests().Where(r => r.Kind is AuditKind.List or AuditKind.Search).Select(r => r.Type.Name).Except(CountsNoReport);

        Assert.Equal(lists.Order(StringComparer.Ordinal), AuditLogStateReports.ListsOfReports.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_command_that_has_a_row_for_the_report_it_showed_is_left_out()
    {
        var showing = Requests()
            .Where(r => r.Kind == AuditKind.Change)
            .Where(r => r.Type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>)
                && (typeof(IAuditSubjects).IsAssignableFrom(i.GetGenericArguments()[0]) || typeof(IAuditSubject).IsAssignableFrom(i.GetGenericArguments()[0]))))
            .Select(r => r.Type.Name);

        Assert.Equal(showing.Order(StringComparer.Ordinal), AuditLogStateReports.ForOneReport.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_command_about_the_report_of_one_record_says_nothing_of_why_it_was_refused()
    {
        var ofOne = Requests()
            .Where(r => r.Kind == AuditKind.Change && r.Type.GetProperties().Any(p => p.PropertyType == typeof(NibrsReportSourceKind)))
            .Select(r => r.Type.Name);

        Assert.Equal(ofOne.Order(StringComparer.Ordinal), AuditLogStateReports.ByHandOfOneReport.Order(StringComparer.Ordinal));
    }
}
