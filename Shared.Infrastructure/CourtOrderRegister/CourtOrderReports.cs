using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.CourtOrderRegister;

// What left the agency, or was made ready to: release copies, blotters and the state's reports. A copy of a removed record goes
// with it by the catalog's keys; here are the copies of other records that carried it.
internal sealed partial class CourtOrderRemoval
{
    /// <summary>
    /// What was decided or confirmed about a removed record on the release copies of a report that stays, and the file of an issued
    /// copy it was left in. The copy's own row stays, and its download answers that the file is no longer held. Found by what the
    /// copy holds and not by the incident, which the record may have been taken off since. Prepared blotters' decisions too.
    /// </summary>
    private async Task TakeKeyedAsync(CancellationToken cancellationToken)
    {
        var lines = CourtOrderGather.LinesInKeys(_taken);
        if (lines.Count == 0)
            return;
        foreach (var (name, column) in CourtOrderGather.Keyed)
            foreach (var (id, names) in await _tables.SearchAsync(_tables[name], _tables[name].Column(column), null, lines.Keys, cancellationToken))
                _taken.Add(name, id, lines[names]);

        var decisions = _taken.Ids("ReleaseCopyDecisions");
        var carried = (await db.ReleaseCopies.IgnoreQueryFilters().AsNoTracking().Where(c => c.Status == ReleaseCopies.Issued)
                .SelectMany(c => c.Decisions.Where(d => decisions.Contains(d.Id) && d.Decision == ReleaseCopies.Included), (c, d) => new { CopyId = c.Id, d.Id })
                .ToListAsync(cancellationToken))
            .GroupBy(d => d.CopyId).ToDictionary(g => g.Key, g => _taken.LineOf("ReleaseCopyDecisions", g.First().Id));
        var copies = carried.Keys.ToList();
        foreach (var f in await db.ReleaseCopyFiles.IgnoreQueryFilters().AsNoTracking().Where(f => copies.Contains(f.CopyId))
                     .Select(f => new { f.Id, f.CopyId }).ToListAsync(cancellationToken))
            _taken.Add("ReleaseCopyFiles", f.Id, carried[f.CopyId]);
    }

    /// <summary>
    /// The blotters that carried a removed record (A2). Issued: its file goes, its row for the record went by the catalog's key,
    /// and the content it was made from loses the record, also where another row only asked its person's age (that key names the
    /// record, and prints nothing). Prepared and not issued: discarded whole. Whose age was asked because they were on a report they
    /// are taken out of is a person of that report: the question goes from another's arrest on it, and the answer from the blotter.
    /// </summary>
    private async Task TakeBlottersAsync(CancellationToken cancellationToken)
    {
        // A report the person is taken out of was carried as it was with them on it: it goes from the blotter as a removed one does (A2), but
        // what else names it by its number is left, since it stays.
        var removed = CourtOrderGather.LinesInKeys(_taken);
        var records = new Dictionary<Guid, Guid>(removed);
        foreach (var report in _reportsCleared.Values)
            records.TryAdd(report.Incident, report.Line);
        // Nor what a blotter printed of an arrest or a citation that is somebody else's now.
        foreach (var identity in OfAnother())
            records.TryAdd(identity.Record, identity.Line.Id);
        if (records.Count == 0)
            return;

        var rows = _taken.Ids("IssuedPublicOutputRecords");
        var issued = (await db.IssuedPublicOutputs.IgnoreQueryFilters().AsNoTracking()
                .SelectMany(o => o.Records.Where(r => rows.Contains(r.Id)), (o, r) => new { OutputId = o.Id, r.Id }).ToListAsync(cancellationToken))
            .GroupBy(x => x.OutputId).ToDictionary(g => g.Key, g => _taken.LineOf("IssuedPublicOutputRecords", g.First().Id));
        var outputs = issued.Keys.ToList();
        foreach (var f in await db.IssuedPublicOutputFiles.IgnoreQueryFilters().AsNoTracking().Where(f => outputs.Contains(f.IssuedOutputId))
                     .Select(f => new { f.Id, f.IssuedOutputId }).ToListAsync(cancellationToken))
            _taken.Add("IssuedPublicOutputFiles", f.Id, issued[f.IssuedOutputId]);

        var askedOn = await ArrestsLeftOnClearedAsync(cancellationToken);
        bool IsAsked(BlotterRowContent row, BlotterHeldPerson person) =>
            askedOn[row.RecordId].Any(report => CourtOrderGather.IsAbout(person.Key, report.People));

        var prepared = _tables["PreparedPublicOutputs"];
        var holding = (await _tables.SearchAsync(prepared, prepared.Column(nameof(PreparedPublicOutput.ContentJson)), null,
                records.Keys.Concat(askedOn.Select(a => a.Key)).ToHashSet(), cancellationToken))
            .GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.Select(x => x.Names).ToList());
        var ids = holding.Keys.ToList();
        var discarded = new List<(string, Guid, Guid)>();
        foreach (var output in await db.PreparedPublicOutputs.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(cancellationToken))
        {
            var on = holding[output.Id];
            var carried = on.Exists(records.ContainsKey);
            var content = output.Status == PublicOutputs.Issued || !carried ? PublicOutputContent.Deserialize<BlotterContent>(output.ContentJson) : null;
            if (!carried && !content!.Rows.Any(r => r.HeldPeople.Any(p => IsAsked(r, p))))
                continue; // it only has another's arrest, and asks nothing about the person
            var line = carried ? records[on.First(records.ContainsKey)] : askedOn[on[0]].First().Line;
            if (output.Status != PublicOutputs.Issued)
            {
                discarded.Add(("PreparedPublicOutputs", output.Id, line));
                continue;
            }
            var gone = content!.Rows.Where(r => records.ContainsKey(r.RecordId)).ToList();
            var numbers = gone.Where(r => removed.ContainsKey(r.RecordId)).SelectMany(r => new[] { r.Printed.Number, r.Reference }).OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            var left = content with
            {
                Rows = content.Rows.Except(gone)
                    .Select(r => r with { HeldPeople = r.HeldPeople.Where(p => !CourtOrderGather.IsAbout(p.Key, records.Keys) && !IsAsked(r, p)).ToList() })
                    .Select(r => r.Printed.LinkedIncident is { } incident && numbers.Contains(incident)
                        ? r with { Printed = r.Printed with { LinkedIncident = null } }
                        : r).ToList(),
            };
            var column = prepared.Column(nameof(PreparedPublicOutput.ContentJson));
            _edits.Add(new CourtOrderEdit(prepared.Name, output.Id, line, [column],
                new Dictionary<string, object?> { [column] = PublicOutputContent.Serialize(left) }));
            // What was answered about them, unless another report on the blotter still asks it.
            var people = _reportsCleared.Values.Where(r => !r.IsStillOn && (on.Contains(r.Incident) || on.Exists(id => askedOn[id].Contains(r)))).SelectMany(r => r.People)
                .Concat(OfAnother().Where(i => on.Contains(i.Record)).SelectMany(i => i.People.Append(i.Record))).ToList();
            foreach (var decision in output.Decisions.Where(d => CourtOrderGather.IsAbout(d.Key, people) && !left.Rows.Any(r => r.HeldPeople.Any(p => p.Key == d.Key))))
                _taken.Add("PreparedPublicOutputDecisions", decision.Id, line);
        }
        await _walk.FollowAsync(_taken, discarded, null, Follows, cancellationToken);
    }

    /// <summary>The arrests that stay on the reports a person is out of altogether, each with those reports: a blotter asks for one what its reports ask.</summary>
    private async Task<ILookup<Guid, ClearedReport>> ArrestsLeftOnClearedAsync(CancellationToken cancellationToken)
    {
        var incidents = _reportsCleared.Values.Where(r => !r.IsStillOn).Select(r => r.Incident).ToList();
        return (await db.IncidentArrestLinks.IgnoreQueryFilters().AsNoTracking().Where(l => incidents.Contains(l.IncidentId))
                .Select(l => new { l.ArrestId, l.IncidentId }).ToListAsync(cancellationToken))
            .Where(l => !_taken.Has("Arrests", l.ArrestId)).ToLookup(l => l.ArrestId, l => _reportsCleared[l.IncidentId]);
    }

    /// <summary>
    /// The state's crime reports (D24 as A1 changed it). A report of the removed record that the state holds, or that waits for
    /// its answer, refuses the order: deleting it here would delete the only keys a response could be matched by, or a delete be
    /// sent with. So does one in a file made and not sent, which would still carry the record to the state. A report of an
    /// incident that stays is cut to its keys, so that the next check builds it again from what is left. So is the report of an arrest or a citation
    /// that is somebody else's now: the state's copy says the wrong person, and only by those keys can it be sent another in its place.
    /// </summary>
    private async Task TakeStateReportsAsync(CancellationToken cancellationToken)
    {
        var removed = new[] { "Arrests", "Citations", "Incidents" }
            .SelectMany(t => _taken.Ids(t).Select(id => (Id: id, Line: _taken.LineOf(t, id)))).ToDictionary(x => x.Id, x => x.Line);
        var changed = OfAnother().ToDictionary(i => i.Record, i => i.Line.Id);
        if (removed.Count == 0 && _reportsCleared.Count == 0 && changed.Count == 0)
            return;
        var ids = removed.Keys.Concat(changed.Keys).ToList();
        var written = ids.Select(id => id.ToString("D")).ToList();
        var staying = _incidents.Keys.ToList();
        var submissions = db.NibrsSubmissions.IgnoreQueryFilters().AsNoTracking().Where(s => s.AgencyId == order.AgencyId);

        if (await CourtOrderGather.PreparingAsync(db, order.AgencyId, cancellationToken))
            foreach (var line in removed.Values.Concat(changed.Values).Concat(_reportsCleared.Values.Select(r => r.Line)).Distinct())
                Refuse(line, "A monthly report to the state is being prepared. Try again when it is done.");

        var items = await submissions
            .SelectMany(s => s.Items.Where(i => (i.SourceId != null && (ids.Contains(i.SourceId.Value) || staying.Contains(i.SourceId.Value)))
                                                || (i.ContributingRecords != null && written.Any(w => i.ContributingRecords.Contains(w)))),
                (s, i) => new
                {
                    SubmissionId = s.Id, s.Status, i.Id, i.Held, i.SourceKind, i.SourceId, i.Outcome, i.Projection, i.ContributingRecords, i.ReportNumber,
                })
            .ToListAsync(cancellationToken);
        var reached = new Dictionary<Guid, Guid>();
        var ownItems = new Dictionary<Guid, Guid>();
        var ownNumbers = new Dictionary<(Guid, string), Guid>();
        var cut = _incidents.ToDictionary(i => i.Key, i => i.Value.First());
        // The reports of arrests and citations that stay: of a changed one, and of another in which it is told of as one of the same apprehension.
        var cutOfArrestee = new Dictionary<Guid, Guid>(changed);
        foreach (var i in items)
        {
            var contributed = NibrsContributingRecord.Split(i.ContributingRecords).Where(r => removed.ContainsKey(r.Id)).ToList();
            var isOfChanged = NibrsContributingRecord.Split(i.ContributingRecords).Where(r => changed.ContainsKey(r.Id)).Select(r => (Guid?)changed[r.Id]).FirstOrDefault();
            var own = i.SourceId is { } source && removed.ContainsKey(source);
            var line = own ? removed[i.SourceId!.Value] : contributed.Count > 0 ? removed[contributed[0].Id]
                : isOfChanged ?? (cut.TryGetValue(i.SourceId!.Value, out var ofIncident) ? ofIncident : changed[i.SourceId.Value]);
            if (!i.Held)
                reached.TryAdd(i.SubmissionId, line);
            if (!i.Held && i.Status == NibrsSubmissionStatus.Prepared)
                Refuse(line, $"It is in a monthly report to the state that was made and not sent. {(order.Again ? "Discard" : "Send or discard")} that one first.");

            if (own || (i.SourceKind != NibrsReportSourceKind.Incident && contributed.Count > 0))
            {
                // The record's own report, or another record's of the same apprehension that this one is part of. What the state
                // held of its own was settled before the order was carried out the first time.
                if (i.Outcome == NibrsSubmissionOutcome.Pending && !(own && order.Again))
                    Refuse(line, "It was reported to the state, which has not answered. Record the answer first.");
                else if (!own && i.Outcome is NibrsSubmissionOutcome.Accepted or NibrsSubmissionOutcome.AcceptedWithWarnings)
                    Refuse(line, HeldByState);
            }
            else if (i.SourceId is { } ofSource)
            {
                // The arrest was on the incident when it was reported, and may have been taken off it since.
                (i.SourceKind == NibrsReportSourceKind.Incident ? cut : cutOfArrestee).TryAdd(ofSource, line);
            }

            var set = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (own)
            {
                foreach (var column in new[]
                         {
                             nameof(NibrsSubmissionItem.Projection), nameof(NibrsSubmissionItem.ProjectionVersion), nameof(NibrsSubmissionItem.Fingerprint),
                             nameof(NibrsSubmissionItem.ContributingRecords), nameof(NibrsSubmissionItem.SourceId),
                             nameof(NibrsSubmissionItem.SourceRecordNumber), nameof(NibrsSubmissionItem.ReportNumber),
                             nameof(NibrsSubmissionItem.DeleteOri), nameof(NibrsSubmissionItem.DeleteNumber), nameof(NibrsSubmissionItem.DeleteDate),
                             nameof(NibrsSubmissionItem.HoldReasons),
                         })
                    set[column] = null;
                ownItems[i.Id] = line;
                if (i.ReportNumber is { Length: > 0 } number)
                    ownNumbers.TryAdd((i.SubmissionId, number), line);
            }
            else
            {
                if (contributed.Count > 0)
                    set[nameof(NibrsSubmissionItem.ContributingRecords)] =
                        NibrsContributingRecord.Join(NibrsContributingRecord.Split(i.ContributingRecords).Where(r => !removed.ContainsKey(r.Id))) is { Length: > 0 } rest
                            ? rest
                            : null;
                if (!string.IsNullOrEmpty(i.Projection))
                {
                    // Another's report that a removed record was part of holds no more than that record's apprehension.
                    var isCut = i.SourceKind == NibrsReportSourceKind.Incident || contributed.Count == 0;
                    var shape = isCut ? ShapeOf(i.Projection) : null;
                    if (shape is null && isCut)
                        Refuse(line, UnreadableReport);
                    set[nameof(NibrsSubmissionItem.Projection)] = shape;
                }
            }
            Edit("NibrsSubmissionItems", i.Id, line, set);
        }

        // What the state said of the removed report: a line it could match to the item, and one it could not but that quotes its number.
        var itemIds = ownItems.Keys.ToList();
        var answered = ownNumbers.Keys.Select(k => k.Item1).Distinct().ToList();
        foreach (var r in await db.Set<NibrsSubmissionResult>().IgnoreQueryFilters().AsNoTracking()
                     .Where(r => (r.ItemId != null && itemIds.Contains(r.ItemId.Value)) || (r.ItemId == null && answered.Contains(r.SubmissionId)))
                     .Select(r => new { r.Id, r.ItemId, r.SubmissionId, r.ReturnedNumber }).ToListAsync(cancellationToken))
            if (r.ItemId is { } item)
                _taken.Add("NibrsSubmissionResults", r.Id, ownItems[item]);
            else if (r.ReturnedNumber is { } number && ownNumbers.TryGetValue((r.SubmissionId, number.Trim()), out var line))
                _taken.Add("NibrsSubmissionResults", r.Id, line);

        // The clerk's own additions to a preparation name the report by its record.
        var writtenRemoved = removed.Keys.Select(id => id.ToString("D")).ToList();
        foreach (var s in await submissions.Where(s => s.IncludedReports != null && writtenRemoved.Any(w => s.IncludedReports!.Contains(w)))
                     .Select(s => new { s.Id, s.IncludedReports }).ToListAsync(cancellationToken))
        {
            var sources = NibrsReportSource.Split(s.IncludedReports);
            Edit("NibrsSubmissions", s.Id, removed[sources.First(x => removed.ContainsKey(x.Id)).Id], new Dictionary<string, object?>
            {
                [nameof(NibrsSubmission.IncludedReports)] =
                    NibrsReportSource.Join(sources.Where(x => !removed.ContainsKey(x.Id))) is { Length: > 0 } rest ? rest : null,
            });
        }

        await FindFormerReportsAsync(cut, cancellationToken);
        _reported.UnionWith(cut.Keys);
        var reported = ids.Concat(cut.Keys).Concat(cutOfArrestee.Keys).ToList();
        foreach (var s in await db.NibrsReportStates.IgnoreQueryFilters().AsNoTracking().Where(s => reported.Contains(s.SourceId))
                     .Select(s => new { s.Id, s.SourceId, s.DeletedOn, s.AcceptedProjection }).ToListAsync(cancellationToken))
        {
            if (removed.TryGetValue(s.SourceId, out var own))
            {
                // Its row went by the catalog's key. Once the state has deleted its copy nothing waits on the keys.
                if (s.DeletedOn is null && !order.Again)
                    Refuse(own, HeldByState);
                continue;
            }
            var line = cut.TryGetValue(s.SourceId, out var ofIncident) ? ofIncident : cutOfArrestee[s.SourceId];
            var set = new Dictionary<string, object?> { [nameof(NibrsReportState.ChangeSummary)] = null, [nameof(NibrsReportState.CurrentFingerprint)] = null };
            if (s.AcceptedProjection.Length > 0)
            {
                set[nameof(NibrsReportState.AcceptedProjection)] = ShapeOf(s.AcceptedProjection);
                if (set[nameof(NibrsReportState.AcceptedProjection)] is null)
                    Refuse(line, UnreadableReport);
            }
            Edit("NibrsReportStates", s.Id, line, set);
        }

        // The file as it was sent and the state's answers cannot be changed and still be what they are (A1): named as not cleared.
        var sent = reached.Keys.ToList();
        foreach (var id in await db.Set<NibrsSubmissionStoredFile>().IgnoreQueryFilters().AsNoTracking().Where(f => sent.Contains(f.SubmissionId))
                     .Select(f => f.SubmissionId).ToListAsync(cancellationToken))
            NotCleared("NibrsSubmissionFiles", reached[id], 1);
        foreach (var id in await db.Set<NibrsSubmissionResponse>().IgnoreQueryFilters().AsNoTracking().Where(r => sent.Contains(r.SubmissionId))
                     .Select(r => r.SubmissionId).ToListAsync(cancellationToken))
            NotCleared("NibrsSubmissionResponses", reached[id], 1);
    }

    /// <summary>
    /// A report the state accepted of an incident a removed arrest or citation was taken off before: when it was keyed in by hand,
    /// no submission says who was on it, but the arrestee's segment still has the record's number.
    /// </summary>
    private async Task FindFormerReportsAsync(Dictionary<Guid, Guid> cut, CancellationToken cancellationToken)
    {
        var changed = OfAnother().ToDictionary(i => i.Record, i => i.Line.Id);
        var arrests = _taken.Ids("Arrests").Union(OfAnother("Arrests").Select(i => i.Record)).ToList();
        var citations = _taken.Ids("Citations").Union(OfAnother("Citations").Select(i => i.Record)).ToList();
        var numbers = (await db.Arrests.IgnoreQueryFilters().AsNoTracking().Where(a => arrests.Contains(a.Id))
                .Select(a => new { a.Id, Number = a.ArrestNum }).ToListAsync(cancellationToken))
            .Select(a => (Line: changed.TryGetValue(a.Id, out var line) ? line : _taken.LineOf("Arrests", a.Id), a.Number))
            .Concat((await db.Citations.IgnoreQueryFilters().AsNoTracking().Where(c => citations.Contains(c.Id))
                    .Select(c => new { c.Id, Number = c.CitationNum }).ToListAsync(cancellationToken))
                .Select(c => (Line: changed.TryGetValue(c.Id, out var line) ? line : _taken.LineOf("Citations", c.Id), c.Number)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Number));
        foreach (var (line, number) in numbers)
        {
            var transaction = NibrsTransactionNumber.From(number).Value;
            if (transaction.Length == 0)
                continue;
            foreach (var s in await db.NibrsReportStates.IgnoreQueryFilters().AsNoTracking()
                         .Where(s => s.AgencyId == order.AgencyId && s.SourceKind == NibrsReportSourceKind.Incident && s.AcceptedProjection.Contains(transaction))
                         .Select(s => new { s.SourceId, s.AcceptedProjection }).ToListAsync(cancellationToken))
                if (!_taken.Has("Incidents", s.SourceId) && NibrsReportJson.TryReadAnyVersion(s.AcceptedProjection) is NibrsIncidentReport report
                    && report.Arrestees.Any(a => a.TransactionNumber == transaction)
                    && !await AnotherHasNumberAsync(s.SourceId, transaction, cancellationToken))
                    cut.TryAdd(s.SourceId, line);
        }
    }

    /// <summary>Whether an arrest or a citation that stays on the incident reports under this number: the segment is then its own.</summary>
    private async Task<bool> AnotherHasNumberAsync(Guid incidentId, string transaction, CancellationToken cancellationToken)
    {
        var numbers = (await db.IncidentArrestLinks.IgnoreQueryFilters().AsNoTracking().Where(l => l.IncidentId == incidentId)
                .Join(db.Arrests.IgnoreQueryFilters(), l => l.ArrestId, a => a.Id, (_, a) => new { a.Id, Number = a.ArrestNum }).ToListAsync(cancellationToken))
            .Where(a => !_taken.Has("Arrests", a.Id))
            .Concat((await db.IncidentCitationLinks.IgnoreQueryFilters().AsNoTracking().Where(l => l.IncidentId == incidentId)
                    .Join(db.Citations.IgnoreQueryFilters(), l => l.CitationId, c => c.Id, (_, c) => new { c.Id, Number = c.CitationNum }).ToListAsync(cancellationToken))
                .Where(c => !_taken.Has("Citations", c.Id)));
        return numbers.Any(n => NibrsTransactionNumber.From(n.Number).Value == transaction);
    }

    private const string HeldByState =
        "The state holds its crime report. Until the owner decides how a report is taken back after an expunction, the system does not remove it.";

    private const string UnreadableReport =
        "A crime report of a record that stays cannot be read, so the person cannot be taken out of it.";

    private void Edit(string table, Guid id, Guid line, Dictionary<string, object?> set)
    {
        if (set.Count == 0)
            return;
        var at = _tables[table];
        var columns = set.ToDictionary(x => at.Column(x.Key), x => x.Value, StringComparer.Ordinal);
        _edits.Add(new CourtOrderEdit(table, id, line, [.. columns.Keys], columns));
    }

    /// <summary>
    /// An incident's report cut to its shape (A1): its keys, and whether it was a standalone Texas Segment 9, which the state's
    /// delete record has to say. Nothing of an offender, a victim or an arrestee. An arrest's own report is cut to the number and the date the state knows
    /// it by. Null when the report cannot be read.
    /// </summary>
    internal static string? ShapeOf(string projection)
    {
        if (NibrsReportJson.TryReadAnyVersion(projection) is NibrsGroupBArrestReport arrest)
            return NibrsReportJson.Serialize(arrest with
            {
                Arrestee = new NibrsArresteeSegment(
                    arrest.Arrestee.SequenceNumber, arrest.Arrestee.TransactionNumber, arrest.Arrestee.ArrestDate, null, null, null, [], null, null, null, null, null, null),
            });
        if (NibrsReportJson.TryReadAnyVersion(projection) is not NibrsIncidentReport report)
            return null;
        return NibrsReportJson.Serialize(report with
        {
            Administrative = new NibrsAdministrativeSegment(
                report.Administrative.IncidentNumber, report.Administrative.IncidentDate, null, null, null, string.Empty, null),
            Offenses = [],
            Property = [],
            Victims = [],
            Offenders = [],
            Arrestees = [],
            TexasFamilyViolence = null,
            TexasSexualAssault = NibrsAcceptedReport.IsStandaloneSegment9(report) ? [new TexasSexualAssaultSegment(0, 0, [], null, null, null)] : [],
            TexasDrugSeizure = null,
        });
    }
}
