namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// Record numbers for a test class that does not derive from <c>MasterIndexHarness</c>: the prefix and a count of the
/// numbers asked for so far, so they are the same on every run and no two in one test collide (a random number now and
/// then did, or held digits an assertion expected absent). A test class holds one per instance, and xunit makes an
/// instance, with a database of its own, for each test.
/// </summary>
public sealed class RecordNumberCounter
{
    private int _count;

    public string Next(string prefix) => $"{prefix}{Interlocked.Increment(ref _count):D5}";
}
