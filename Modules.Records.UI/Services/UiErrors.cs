using FluentValidation;

namespace Modules.Records.UI.Services;

/// <summary>A failure as a classic page shows it (moved out of <c>CaseService</c>, removed with the classic incident page in B4).</summary>
public static class UiErrors
{
    /// <summary>A message fit for the page: validation failures as plain sentences, otherwise the exception's message.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        ValidationException v when v.Errors.Any() => string.Join(" ", v.Errors.Select(e => e.ErrorMessage).Distinct()),
        _ => ex.Message,
    };
}
