using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Tests.Time;

public class DateTimeLocalInputHelperTests
{
    [Theory]
    [InlineData("2025-07-04T14:30")]
    [InlineData("2025-07-04T14:30:00")]      // what Blazor's change event sends
    [InlineData("2025-07-04T14:30:59")]
    [InlineData("2025-07-04T14:30:15.250")]
    public void TryParse_AcceptsTheFormsABrowserAndBlazorSend_ToTheMinute(string value)
    {
        Assert.True(DateTimeLocalInputHelper.TryParse(value, out var parsed));
        Assert.Equal(new DateTime(2025, 7, 4, 14, 30, 0), parsed);
        Assert.Equal(DateTimeKind.Unspecified, parsed.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("07/04/2025 14:30")]
    [InlineData("2025-07-04")]
    public void TryParse_RefusesOtherForms(string value)
    {
        Assert.False(DateTimeLocalInputHelper.TryParse(value, out _));
    }
}
