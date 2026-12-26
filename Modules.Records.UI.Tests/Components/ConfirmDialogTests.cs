using Bunit;
using Modules.Records.UI.Components;

namespace Modules.Records.UI.Tests.Components;

/// <summary>
/// The Blazor pages' confirmation window. Enter belongs to whichever button has the focus, which the browser turns into that button's
/// click: the window itself must not confirm on it, or Enter on Cancel deletes what somebody meant to keep.
/// </summary>
public sealed class ConfirmDialogTests : IDisposable
{
    private readonly BunitContext _context = new();
    private int _confirmed;
    private int _cancelled;

    public ConfirmDialogTests() => _context.JSInterop.Mode = JSRuntimeMode.Loose;

    public void Dispose() => _context.Dispose();

    private IRenderedComponent<ConfirmDialog> Open() => _context.Render<ConfirmDialog>(p => p
        .Add(x => x.Visible, true)
        .Add(x => x.OnConfirm, () => _confirmed++)
        .Add(x => x.OnCancel, () => _cancelled++));

    [Theory]
    [InlineData("button.btn-secondary")]
    [InlineData("button.btn-danger")]
    public void Enter_on_a_button_is_left_to_that_button(string button)
    {
        var dialog = Open();

        // The key press bubbles from the button to the window. The click the browser makes of it is the button's own.
        dialog.Find(button).KeyDown("Enter");

        Assert.Equal((0, 0), (_confirmed, _cancelled));
    }

    [Fact]
    public void The_focus_starts_on_Confirm_and_each_button_does_what_it_says()
    {
        var dialog = Open();

        _context.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(dialog.Find("button.btn-danger"));
        dialog.Find("button.btn-danger").Click();
        Assert.Equal((1, 0), (_confirmed, _cancelled));
        dialog.Find("button.btn-secondary").Click();
        Assert.Equal((1, 1), (_confirmed, _cancelled));
    }

    [Fact]
    public void Escape_cancels()
    {
        var dialog = Open();

        dialog.Find("button.btn-danger").KeyDown("Escape");

        Assert.Equal((0, 1), (_confirmed, _cancelled));
    }
}
