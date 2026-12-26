namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// Draws a filing packet as its PDF (roadmap 1.8, D26), inside the command that puts the packet and its files into one ZIP. The
/// host's, which holds the PDF library: this project has none.
/// </summary>
public interface IFilingPacketRenderer
{
    byte[] Render(FilingPacket packet);
}
