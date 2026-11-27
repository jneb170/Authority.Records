namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>The Texas charge catalog seed, <c>Documents/charges.tx.json</c>, found above the test output directory.</summary>
internal static class ChargeSeedFile
{
    public static string Path
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var candidate = System.IO.Path.Combine(dir.FullName, "Documents", "charges.tx.json");
                if (File.Exists(candidate)) return candidate;
            }
            throw new FileNotFoundException("Documents/charges.tx.json not found above the test output directory.");
        }
    }
}
