namespace ShuzukoControl.Core.Models;

public sealed class AudioEndpointInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsDefault { get; set; }

    public override string ToString() => Name;
}

public sealed class AudioRoutingConfig
{
    public bool AutoSwitchOnRazerDock { get; set; } = true;
    public bool AutoSwitchOnGame { get; set; }
    public string GameProcessNames { get; set; } = "cs2";

    public string DesktopPlaybackId { get; set; } = string.Empty;
    public string DesktopCaptureId { get; set; } = string.Empty;
    public string HeadsetPlaybackId { get; set; } = string.Empty;
    public string HeadsetCaptureId { get; set; } = string.Empty;
}
