namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Where an output too large to hold in memory is put together before any of it is sent (roadmap 1.8, D26): a temporary file of
/// the host's, on the uploads volume beside the record file store, so what is criminal justice information stays on the disk that
/// is kept for it.
/// </summary>
public interface IOutputBuffer
{
    /// <summary>
    /// A new, empty file to write and then read back, that only the host may read and that is deleted when the stream is
    /// disposed; null when <paramref name="expectedBytes"/> would leave the disk too little room for everything else on it.
    /// </summary>
    Stream? TryCreate(long expectedBytes);
}
