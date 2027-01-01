namespace Modules.Records.Domain.Common.History;

/// <summary>What sort of entry a fact is (roadmap 1.29, D7).</summary>
public static class IndexFactKinds
{
    /// <summary>What the record said before its first fact of the field, written with that fact (D5).</summary>
    public const string First = "First";

    public const string Changed = "Changed";
    public const string Corrected = "Corrected";

    /// <summary>The field was blank.</summary>
    public const string Filled = "Filled";

    /// <summary>The value was taken off. It says nothing about the person.</summary>
    public const string Emptied = "Emptied";

    /// <summary>A report gives the value the record has.</summary>
    public const string SeenAgain = "SeenAgain";

    public const string Imported = "Imported";

    /// <summary>A merge took the value from the record that was merged in.</summary>
    public const string Merged = "Merged";

    /// <summary>What the record shows again since a merge was undone.</summary>
    public const string Unmerged = "Unmerged";

    public static readonly IReadOnlyList<string> All =
        [First, Changed, Corrected, Filled, Emptied, SeenAgain, Imported, Merged, Unmerged];
}

/// <summary>Who said that a fact is of its <see cref="IndexFactKinds">kind</see>.</summary>
public static class IndexFactSaidBy
{
    public const string Person = "Person";

    /// <summary>The kind is plain from what was saved, or the rule for the field gives it: nobody had to be asked.</summary>
    public const string Default = "Default";

    /// <summary>
    /// An identity field changed and nobody was asked whether it changed or had been wrong (D9): history says "changed, reason
    /// not stated".
    /// </summary>
    public const string Nobody = "Nobody";

    public static readonly IReadOnlyList<string> All = [Person, Default, Nobody];
}

/// <summary>What made a fact (roadmap 1.29, D2).</summary>
public static class IndexFactOrigins
{
    public const string Edit = "Edit";
    public const string Report = "Report";
    public const string LicenseScan = "LicenseScan";

    /// <summary>A merge, or its undoing: the kind says which.</summary>
    public const string Merge = "Merge";

    public const string Import = "Import";

    /// <summary>Another agency's proposed update, applied.</summary>
    public const string Proposal = "Proposal";

    public static readonly IReadOnlyList<string> All = [Edit, Report, LicenseScan, Merge, Import, Proposal];
}
