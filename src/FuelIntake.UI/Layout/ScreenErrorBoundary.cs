using FuelIntake.Core.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace FuelIntake.UI.Layout;

/// <summary>
/// A screen that hits an unexpected error shows it in place, with "Try again", instead of closing the whole app
/// (the desktop app used to shut down on any error in a screen). The error is written to the app's log.
/// </summary>
public sealed class ScreenErrorBoundary : ErrorBoundaryBase
{
    [Inject] private IServiceProvider Services { get; set; } = default!;

    /// <summary>Changing it (another screen or client) clears the error.</summary>
    [Parameter] public object? ResetKey { get; set; }

    private object? lastKey;

    protected override void OnParametersSet()
    {
        if (CurrentException is not null && !Equals(lastKey, ResetKey)) Recover();
        lastKey = ResetKey;
    }

    protected override Task OnErrorAsync(Exception exception)
    {
        try { (Services.GetService(typeof(IAppLog)) as IAppLog)?.Write("Screen error", exception); }
        catch (Exception) { /* logging must never make it worse */ }
        return Task.CompletedTask;
    }

    protected override void BuildRenderTree(RenderTreeBuilder b)
    {
        if (CurrentException is null) { b.AddContent(0, ChildContent); return; }
        b.OpenElement(1, "section");
        b.AddAttribute(2, "class", "card screen-error");
        b.OpenElement(3, "h2"); b.AddContent(4, "Something went wrong on this screen"); b.CloseElement();
        b.OpenElement(5, "p");
        b.AddContent(6, "Your work up to this point is saved. Try again; if it keeps happening, send Steve this message:");
        b.CloseElement();
        b.OpenElement(7, "p"); b.AddAttribute(8, "class", "problem");
        b.AddContent(9, $"{CurrentException.GetType().Name}: {CurrentException.Message}");
        b.CloseElement();
        b.OpenElement(10, "button");
        b.AddAttribute(11, "class", "secondary");
        b.AddAttribute(12, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, Recover));
        b.AddContent(13, "Try again");
        b.CloseElement();
        b.CloseElement();
    }
}
