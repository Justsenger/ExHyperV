namespace ExHyperV.Services;

// Negotiation may finish after a viewer subscribes, or before it joins a shared source.
internal interface IConsoleDesktopScaleSource
{
    bool RequiresLocalDesktopScale { get; }
    event Action? DesktopScaleModeChanged;
}
