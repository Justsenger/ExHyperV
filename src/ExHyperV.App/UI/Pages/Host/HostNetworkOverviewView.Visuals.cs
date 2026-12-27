using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostNetworkOverviewView
{
    private enum SocketRole { NicOut, SwitchIn, SwitchOut, VmIn }

    private sealed class SocketNode
    {
        internal required string Id { get; init; }
        internal required SocketRole Role { get; init; }
        internal required NetworkBox Box { get; init; }
        internal required Point Position { get; init; }
        internal required Color BaseColor { get; init; }
        internal required bool Disconnected { get; init; }
        internal required Grid Host { get; init; }
        internal required Ellipse Ring { get; init; }
        internal required Ellipse Core { get; init; }
    }

    private sealed class PendingWireVisual
    {
        internal required ShapePath Path { get; init; }
        internal required Ellipse StartDot { get; init; }
        internal required Ellipse EndDot { get; init; }
        internal required Point[] Samples { get; init; }
        internal required Color BaseColor { get; init; }
        internal double Phase { get; set; }
        internal string? SwitchHostAttachId { get; init; }
    }

    private sealed class DissolvingStroke
    {
        internal required ShapePath Path { get; init; }
        internal double Age { get; set; }
        internal double Duration { get; init; }
    }

    private sealed class PowderParticle
    {
        internal required Ellipse Visual { get; init; }
        internal double X { get; set; }
        internal double Y { get; set; }
        internal double Vx { get; set; }
        internal double Vy { get; set; }
        internal double Age { get; set; }
        internal double Delay { get; init; }
        internal double Lifetime { get; init; }
        internal double Size { get; init; }
        internal double WobblePhase { get; init; }
        internal double WobbleAmp { get; init; }
    }
}
