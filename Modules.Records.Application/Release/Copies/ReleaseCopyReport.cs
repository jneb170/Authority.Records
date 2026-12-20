using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Copies;

/// <summary>
/// Draws an issued release copy (roadmap 1.19, D18): the host renders the report model to the PDF that is stored and
/// handed to the requester. It is called inside the issue command, before the save, so a copy that cannot be drawn is
/// never recorded as issued.
/// </summary>
public interface IReleaseCopyRenderer
{
    byte[] Render(RecordReport report);
}

/// <summary>
/// Composes the public report model of a copy from its decided elements (D17, D18). Only included elements and the
/// placeholders for withheld ones reach the model: a withheld value or span is never passed to the renderer. Everything
/// withheld for a protected person is one line, so the copy does not point at the child or the victim.
/// </summary>
internal static class ReleaseCopyReport
{
    public const string Title = "Public release copy";
    public const string WithheldSection = "withheld";

    public sealed record Composed(RecordReport Report, int Included, int Withheld, bool WithholdsUnderRuling);

    private static readonly string[] SectionOrder =
        [IncidentReleaseBuilder.OffenseReport, IncidentReleaseBuilder.Persons, IncidentReleaseBuilder.Arrests, IncidentReleaseBuilder.Narratives];

    /// <summary>What the copy prints for a part withheld under <paramref name="code"/>: its citation, else the protected one.</summary>
    public static string Cite(StateProfile state, string code) =>
        ReleaseReasons.Find(state, code)?.PrintedCitation ?? ReleaseReasons.ProtectedFor(state).PrintedCitation;

    /// <summary>The one line the copy prints when anything was withheld for a protected person (D17).</summary>
    public static string ProtectedLine(StateProfile state) => state.HasPublicInformationAct
        ? "Information confidential by law was withheld (Gov't Code 552.101)."
        : "Information confidential by law was withheld.";

    /// <summary>Composes an issued copy. Every element must be decided: the issue command checks that first.</summary>
    public static Composed Compose(ReleaseBuild build, ReleaseCopy copy, StateProfile state, string? redactionNotice, ReportHeader header)
    {
        var decisions = copy.Decisions.ToDictionary(d => d.ElementKey);
        var protectedCode = ReleaseReasons.ProtectedFor(state).Code;
        string Cite(string code) => ReleaseCopyReport.Cite(state, code);

        var sections = new List<ReportSection>();
        var withheldList = new List<IReadOnlyList<string?>>();
        var (included, withheld, underRuling, protectedWithheld) = (0, 0, false, false);

        foreach (var group in build.For(copy.Kind).GroupBy(e => e.Section).OrderBy(g => Array.IndexOf(SectionOrder, g.Key)))
        {
            var fields = new List<ReportField>();
            var texts = new List<ReportBlock>();
            foreach (var element in group)
            {
                var decision = decisions[element.Key];
                if (!decision.IsIncluded)
                {
                    withheld++;
                    // An element the law now protects is the protected line, whatever reason it was withheld under, so
                    // the list never points at the person (the issue refuses that case first; this is the backstop).
                    if (decision.ReasonCode == protectedCode || element.Protection == ReleaseProtection.Withheld)
                    {
                        protectedWithheld = true; // not printed in place: the one line below covers it
                        continue;
                    }
                    var citation = decision.PrintedCitation ?? Cite(decision.ReasonCode!);
                    underRuling |= state.HasPublicInformationAct && ReleaseReasons.Find(state, decision.ReasonCode)?.NeedsRuling == true;
                    var withheldLabel = element.WithheldLabel ?? element.Label;
                    withheldList.Add([withheldLabel, citation]);
                    if (element.IsFreeText)
                        texts.Add(new ReportText(withheldLabel, null, $"[Withheld: {citation}]"));
                    else
                        fields.Add(new ReportField(withheldLabel, $"[Withheld: {citation}]"));
                    continue;
                }

                included++;
                if (!element.IsFreeText)
                {
                    fields.Add(new ReportField(element.Label, element.Value));
                    continue;
                }

                // Free text: the system's spans and the clerk's, merged, each replaced by its placeholder or pseudonym.
                var clerk = decision.ClerkSpans().Select(s => new ReleaseSpan(s.Start, s.Length, s.ReasonCode, null, Mandatory: false));
                // The list and the ruling flag come from every span before merging: a merged run keeps one reason, so a
                // part withheld under an exception that needs a ruling must not vanish into a protected run beside it.
                var spans = element.MandatorySpans.Concat(clerk).ToList();
                foreach (var span in spans)
                {
                    if (span.ReasonCode == protectedCode)
                    {
                        protectedWithheld = true;
                        continue;
                    }
                    underRuling |= state.HasPublicInformationAct && ReleaseReasons.Find(state, span.ReasonCode)?.NeedsRuling == true;
                    withheldList.Add([$"{element.Label}, part", Cite(span.ReasonCode)]);
                }
                var merged = ReleaseSpanFinder.Merge(spans);
                texts.Add(new ReportText(element.Label, null, ReleaseSpanFinder.Apply(element.Value!, merged, Cite)));
            }

            // A section with nothing included is not printed (never "none", D17); its withheld items are on the list.
            if (!group.Any(e => decisions[e.Key].IsIncluded))
                continue;
            var blocks = new List<ReportBlock>();
            if (fields.Count > 0)
                blocks.Add(new ReportFields(fields));
            blocks.AddRange(texts);
            sections.Add(new ReportSection(group.Key.ToLowerInvariant().Replace(' ', '-'), group.Key, blocks));
        }

        // D17: what was withheld, by label and citation, the protected persons' as one line, then the agency's notice.
        var last = new List<ReportBlock>();
        if (protectedWithheld)
            last.Add(new ReportNote(ProtectedLine(state)));
        if (withheldList.Count > 0)
            last.Add(new ReportTable(["Withheld", "Under"], withheldList));
        if (last.Count == 0)
            last.Add(new ReportNote("Nothing was withheld from this copy."));
        if (!string.IsNullOrWhiteSpace(redactionNotice) && (protectedWithheld || withheldList.Count > 0))
            last.Add(new ReportNote(redactionNotice.Trim()));
        sections.Add(new ReportSection(WithheldSection, "Withheld from this copy", last));

        // The page header and the PDF's title name the incident only when its number is included (D18).
        var label = decisions.TryGetValue("incident.number", out var number) && number.IsIncluded
            ? $"Incident {build.IncidentNumber}"
            : "Incident report";
        var report = new RecordReport(header, Title, label, null, sections, []);
        return new Composed(report, included, withheld, underRuling);
    }
}
