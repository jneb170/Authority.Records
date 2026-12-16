using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;

namespace Modules.Records.Application.Search.Sources;

/// <summary>Builds a source's word test from its branches, so each branch stays a predicate one index serves (A2).</summary>
internal static class SearchPredicates
{
    /// <summary>True when any of the branches is: one <c>OR</c>, for the planner to serve with an index a branch.</summary>
    public static Expression<Func<T, bool>> Any<T>(IReadOnlyList<Expression<Func<T, bool>>> branches)
    {
        if (branches.Count == 0)
            throw new ArgumentException("A word test needs a branch.", nameof(branches));
        var parameter = branches[0].Parameters[0];
        var body = branches[0].Body;
        foreach (var branch in branches.Skip(1))
            body = Expression.OrElse(body, ReplacingExpressionVisitor.Replace(branch.Parameters[0], parameter, branch.Body));
        return Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    /// <summary>True when both are: a branch narrowed by a test of the same row.</summary>
    public static Expression<Func<T, bool>> Both<T>(Expression<Func<T, bool>> first, Expression<Func<T, bool>> second) =>
        Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(first.Body, ReplacingExpressionVisitor.Replace(second.Parameters[0], first.Parameters[0], second.Body)),
            first.Parameters[0]);

    /// <summary>The LIKE pattern for a word anywhere in the text but its start: after a space, lower-cased and escaped.</summary>
    public static string AfterSpaceLowered(string word) => "% " + SearchText.EscapeLike(SearchText.Lower(word)) + "%";
}
