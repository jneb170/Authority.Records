namespace Modules.Records.Application.Attachments;

/// <summary>
/// Temporary files that hold criminal justice information (roadmap 1.8, A6 and D26): readable by the host's own user only, in a
/// directory only that user can list and enter.
/// </summary>
public static class OwnerOnlyFiles
{
    private const int BufferBytes = 81920;

    /// <summary>
    /// Creates the directory, and each missing parent, that the app's user alone can list and enter (0700): the
    /// mode given to <see cref="Directory.CreateDirectory(string, UnixFileMode)"/> reaches only the last directory it makes.
    /// </summary>
    public static void CreateDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
            return;
        }

        if (Directory.Exists(directory))
            return;
        if (Path.GetDirectoryName(directory) is { } parent)
            CreateDirectory(parent);
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Options for a new file only its owner may read (0600 outside Windows).</summary>
    /// <param name="access">Write, or read and write for a file that is read back through the same stream.</param>
    /// <param name="deleteOnClose">The file goes when its stream is disposed.</param>
    public static FileStreamOptions New(FileAccess access = FileAccess.Write, bool deleteOnClose = false)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = access,
            Share = FileShare.None,
            Options = deleteOnClose ? FileOptions.Asynchronous | FileOptions.DeleteOnClose : FileOptions.Asynchronous,
            BufferSize = BufferBytes,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return options;
    }
}
