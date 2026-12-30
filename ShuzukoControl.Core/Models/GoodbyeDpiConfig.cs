namespace ShuzukoControl.Core.Models;

public enum GoodbyeDpiPreset
{
    Preset9,   // -9 (Default recommended: fragment + fake + wrong-seq + wrong-chksum)
    Preset5,   // -5 (Balanced classic)
    Preset6,   // -6 (Wrong-seq mode)
    Preset1,   // -1 (Lightest compatibility mode)
    Custom     // User-defined custom arguments
}

public sealed class GoodbyeDpiConfig
{
    public bool AutoStartWithApp { get; set; } = false;
    public GoodbyeDpiPreset Preset { get; set; } = GoodbyeDpiPreset.Preset9;
    public string CustomArguments { get; set; } = "-9";
    public bool UseCloudflareDns { get; set; } = false;

    /// <summary>
    /// Uses GoodbyeDPI's --blacklist flag so ONLY the listed domains (e.g. Steam) are processed,
    /// leaving Riot Games, CS2 match servers, banking, and all other traffic 100% untouched.
    /// </summary>
    public bool UseDomainListOnly { get; set; } = true;

    public string DomainsText { get; set; } = string.Join(Environment.NewLine, new[]
    {
        "steampowered.com",
        "steamcommunity.com",
        "store.steampowered.com",
        "steamstatic.com",
        "steamcontent.com",
        "steamcdn-a.akamaihd.net",
        "steam-chat.com",
        "steamgames.com",
        "steamusercontent.com"
    });

    /// <summary>
    /// Automatically stops GoodbyeDPI and unloads WinDivert64.sys ONLY while Riot Vanguard games
    /// (Valorant / League of Legends) are running, then auto-resumes when closed. Never pauses on Steam or CS2!
    /// </summary>
    public bool AutoPauseOnRiotVanguard { get; set; } = true;
    public string RiotProcessNames { get; set; } = "VALORANT-Win64-Shipping, League of Legends";

    /// <summary>
    /// Optional custom path to goodbyedpi.exe (empty = default %APPDATA%\ShuzukoControl\Tools\goodbyedpi\goodbyedpi.exe).
    /// </summary>
    public string CustomExePath { get; set; } = string.Empty;
}
