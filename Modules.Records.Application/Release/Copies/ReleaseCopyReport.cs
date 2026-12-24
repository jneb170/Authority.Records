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
/// withheld for a protected person is one line, so the copy does not point at the child or the victim, nor, unless the agency
/// chose to cite it, at the person of an order of nondisclosure.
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

    /// <summary>
    /// The reason a copy gives for a part withheld under <paramref name="code"/>. An order of nondisclosure's is a protected person's
    /// while the agency's <c>NondisclosureReleaseCitation</c> is <c>Shared</c>, the default (3.3 D26): its own citation beside one
    /// arrested person would tell the requester that the order exists. The decision keeps its own code whatever is printed.
    /// </summary>
    public static ReleaseReason PrintedReason(StateProfile state, string? code, string nondisclosureCitation) =>
        ReleaseReasons.Find(state, code) is { } reason
        && (nondisclosureCitation == NondisclosureReleaseCitations.Specific || reason.Code != ReleaseReasons.NondisclosureFor(state).Code)
            ? reason
            : ReleaseReasons.ProtectedFor(state);

    /// <summary>The one line the copy prints when anything was withheld for a protected person (D17).</summary>
    public static string ProtectedLine(StateProfile state) => state.HasPublicInformationAct
        ? "Information confidential by law was withheld (Gov't Code 552.101)."
        : "Information confidential by law was withheld.";

    /// <summary>Composes an issued copy. Every element must be decided: the issue command checks that first.</summary>
    /// <param name="nondisclosureCitation">The agency's <c>NondisclosureReleaseCitation</c> (<see cref="PrintedReason"/>).</param>
    public static Composed Compose(
        ReleaseBuild build, ReleaseCopy copy, StateProfile state, string? redactionNotice, ReportHeader header, string nondisclosureCitation)
    {
        var decisions = copy.Decisions.ToDictionary(d => d.ElementKey);
        var protectedCode = ReleaseReasons.ProtectedFor(state).Code;
        string Cite(string code) => ReleaseCopyReport.Cite(state, code);
        // Whether the agency must ask for a decision is the law's own reason to say, not the one the copy prints.
        bool NeedsRuling(string? code) => state.HasPublicInformationAct && ReleaseReasons.Find(state, code)?.NeedsRuling == true;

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
                    // An element the law now protects is withheld under the law's reason, whatever reason it was withheld
                    // under, so the list never points at the person (the issue refuses that case first; this is the backstop).
                    var byLaw = element.Protection == ReleaseProtection.Withheld;
                    var code = byLaw ? ReleaseReasons.SystemFor(state, element.WithheldUnder).Code : decision.ReasonCode;
                    underRuling |= NeedsRuling(code);
                    var printed = PrintedReason(state, code, nondisclosureCitation);
                    if (printed.Code == protectedCode)
                    {
                        protectedWithheld = true; // not printed in place: the one line below covers it
                        continue;
                    }
                    var citation = byLaw ? printed.PrintedCitation : decision.PrintedCitation ?? printed.PrintedCitation;
                    var withheldLabel = element.WithheldLabel ?? element.Label;
                    withheldList.Add([withheldLabel, citation]);
                    if (element.IsField)
                        fields.Add(new ReportField(withheldLabel, $"[Withheld: {citation}]"));
                    else
                        texts.Add(new ReportText(withheldLabel, null, $"[Withheld: {citation}]"));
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
                var spans = new List<ReleaseSpan>();
                foreach (var span in element.MandatorySpans.Concat(clerk))
                {
                    underRuling |= NeedsRuling(span.ReasonCode);
                    var printed = PrintedReason(state, span.ReasonCode, nondisclosureCitation).Code;
                    spans.Add(span with { ReasonCode = printed });
                    if (printed == protectedCode)
                    {
                        protectedWithheld = true;
                        continue;
                    }
                    withheldList.Add([$"{element.Label}, part", Cite(printed)]);
                }
                var merged = ReleaseSpanFinder.Merge(spans);
                var text = ReleaseSpanFinder.Apply(element.Value!, merged, Cite);
                if (element.IsField)
                    fields.Add(new ReportField(element.Label, text));
                else
                    texts.Add(new ReportText(element.Label, null, text));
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

        // An arrest under an order that whoever issues the copy cannot open: the copy is as true, and the agency's duty as due, as if they
        // could. It is the one line whatever the agency cites, since the order is not theirs to know of (3.3 D25).
        if (build.WithholdsUnseen)
        {
            withheld++;
            protectedWithheld = true;
            underRuling |= NeedsRuling(ReleaseReasons.NondisclosureFor(state).Code);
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
