namespace Modules.Records.Application.DTOs;

/// <summary>
/// The statute and section a citation's linked charges give ("PC 42.01(a)(1)", several separated by
/// semicolons), for a citation whose own section is blank. <see cref="IsStateStatute"/> is true when a
/// charge is known to cite a state statute; false means the charge does not say which box applies.
/// </summary>
public sealed record CitationChargeStatuteDto(string Text, bool IsStateStatute);
