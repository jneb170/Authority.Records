using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests;

/// <summary>An agency on UTC, for a test that does not turn on whose day it is.</summary>
internal static class TestCalendar
{
    public static AgencyCalendar Utc => new(DateTime.UtcNow, TimeZoneInfo.Utc);
}
