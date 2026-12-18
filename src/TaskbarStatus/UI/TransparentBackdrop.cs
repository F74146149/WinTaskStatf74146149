using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WinRT;

namespace TaskbarStatus.UI;

/// <summary>
/// System backdrop that paints nothing, so the window shows the taskbar behind the frames
/// instead of a black plate.
/// </summary>
internal sealed class TransparentBackdrop : SystemBackdrop
{
    private Compositor? _compositor;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        // intentionally empty: no brush = nothing painted behind the content
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        disconnectedTarget.SystemBackdrop = null;
    }
}
