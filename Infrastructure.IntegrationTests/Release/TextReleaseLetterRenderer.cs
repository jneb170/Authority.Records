using System.Text;
using Modules.Records.Application.Release.Letters;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// Stands in for the PDF renderer, which lives in the UI host: writes every line the letter holds as UTF-8, so a test can
/// look for what a letter says and for what it must never say. The UI tests extract the text of a real PDF.
/// </summary>
public sealed class TextReleaseLetterRenderer : IReleaseLetterRenderer
{
    /// <summary>What happens while a letter is drawn, for a test of two people at once.</summary>
    public Action? WhileDrawing { get; set; }

    public byte[] Render(ReleaseLetterDocument document)
    {
        WhileDrawing?.Invoke();
        return Encoding.UTF8.GetBytes(string.Join('\n', document.Lines()));
    }
}
