namespace Modules.Records.Domain.Common.Exceptions;

/// <summary>
/// A citation was issued while elements it must carry were missing (issue #124). The message lists
/// them all, so the officer can fix everything in one pass.
/// </summary>
public sealed class CitationNotReadyToIssueException : DomainException
{
    public IReadOnlyList<CitationIssueProblem> Problems { get; }

    public CitationNotReadyToIssueException(string citationNum, IReadOnlyList<CitationIssueProblem> problems)
        : base("citation.issue.incomplete", BuildMessage(citationNum, problems))
    {
        Problems = problems;
    }

    private static string BuildMessage(string citationNum, IReadOnlyList<CitationIssueProblem> problems)
    {
        var which = string.IsNullOrWhiteSpace(citationNum) ? "This citation" : $"Citation {citationNum}";
        return $"{which} can't be issued yet. Still needed: {string.Join("; ", problems.Select(p => p.Message))}.";
    }
}
