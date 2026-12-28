using Modules.Records.Application.Printing.Reports;

namespace Modules.Records.Application.Arrests.Affidavits;

/// <summary>
/// Draws an arrest's affidavit (post-MVP item 12, PR 2): the host renders the report model to the PDF that is handed out and, unless
/// it is a draft, kept as that print's file. It is called inside the print command, before the save: a second rendering would be
/// another PDF, and what is kept of a sworn affidavit is the paper that was signed.
/// </summary>
public interface IAffidavitRenderer
{
    byte[] Render(RecordReport report);
}
