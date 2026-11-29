namespace Modules.Records.UI.ViewModels;

/// <summary>An exceptional clearance (NIBRS DE 4 and DE 5) as the user enters it: the reason, the date, the conditions confirmed.</summary>
public sealed class ExceptionalClearanceForm
{
    public string? Code { get; set; }
    public DateOnly? Date { get; set; }
    public bool ConditionsConfirmed { get; set; }
}
