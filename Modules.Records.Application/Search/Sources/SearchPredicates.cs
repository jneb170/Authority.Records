using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;

namespace Modules.Records.Application.Search.Sources;

/// <summary>Builds a source's word test from its branches, so each branch stays a predicate one index serves (A2).</summary>
internal static class SearchPredicates
{
    /// <summary>True when any of the branches is: one <c>OR</c>, for the planner to serve with an index a branch.</summary>
    public static Expression<Func<T, bool>> Any<T>(IReadOnlyList<Expression<Func<T, bool>>> branches) => Join(branches, Expression.OrElse);

    /// <summary>True when both tests are.</summary>
    public static Expression<Func<T, bool>> Both<T>(Expression<Func<T, bool>> first, Expression<Func<T, bool>> second) =>
        Join([first, second], Expression.AndAlso);

    private static Expression<Func<T, bool>> Join<T>(
        IReadOnlyList<Expression<Func<T, bool>>> branches, Func<Expression, Expression, BinaryExpression> with)
    {
        if (branches.Count == 0)
            throw new ArgumentException("A word test needs a branch.", nameof(branches));
        var parameter = branches[0].Parameters[0];
        var body = branches[0].Body;
        foreach (var branch in branches.Skip(1))
            body = with(body, ReplacingExpressionVisitor.Replace(branch.Parameters[0], parameter, branch.Body));
        return Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    /// <summary>The LIKE pattern for a word anywhere in the text but its start: after a space, lower-cased and escaped.</summary>
    public static string AfterSpaceLowered(string word) => "% " + SearchText.EscapeLike(SearchText.Lower(word)) + "%";

    /// <summary>A rank to order by, best first: 0 when the test holds, else 1.</summary>
    public static Expression<Func<T, int>> FirstWhen<T>(Expression<Func<T, bool>> test) =>
        Expression.Lambda<Func<T, int>>(
            Expression.Condition(test.Body, Expression.Constant(0), Expression.Constant(1)), test.Parameters);

    /// <summary>
    /// The ids of a group's candidates: the union of one id set a branch the term has, each a statement one index serves
    /// (A2), for a source whose branches are not all in one table (a vehicle's plates). Null when the term has none.
    /// </summary>
    public static IQueryable<Guid>? Union(IEnumerable<IQueryable<Guid>> sets) =>
        sets.Aggregate((IQueryable<Guid>?)null, (all, set) => all is null ? set : all.Union(set));

    /// <summary>
    /// Whether a value fits a LIKE pattern that holds no escape (a plate pattern: <c>_</c> for one character, <c>%</c> for
    /// any run), as the database would decide it, so a row can say what it matched without another statement.
    /// </summary>
    public static bool FitsLike(string? value, string pattern)
    {
        if (value is null)
            return false;

        // A wildcard match that returns to the last % on a mismatch: no regular expression, no backtracking beyond one %.
        int v = 0, p = 0, star = -1, resume = 0;
        while (v < value.Length)
        {
            if (p < pattern.Length && (pattern[p] == '_' || pattern[p] == value[v]))
            {
                v++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '%')
            {
                star = p++;
                resume = v;
            }
            else if (star >= 0)
            {
                p = star + 1;
                v = ++resume;
            }
            else
                return false;
        }

        while (p < pattern.Length && pattern[p] == '%')
            p++;
        return p == pattern.Length;
    }
}
