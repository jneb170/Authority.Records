using System.Text;
using Modules.Records.Application.Release.Letters;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// Stands in for the PDF renderer, which lives in the UI host: writes every line the letter holds as UTF-8, so a test can
/// look for what a letter says and for what it must never say. The UI tests extract the text of a real PDF.
/// </summary>
public sealed class TextReleaseLetterRenderer : IReleaseLetterRenderer
{
    public byte[] Render(ReleaseLetterDocument document) => Encoding.UTF8.GetBytes(string.Join('\n', document.Lines()));
}
