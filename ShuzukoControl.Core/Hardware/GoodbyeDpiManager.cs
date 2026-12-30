using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Clean external runner & manager for ValdikSS/GoodbyeDPI (no WinDivert binaries bundled inside ShuzukoControl-Setup.exe).
/// - Downloads official x86_64 release directly from GitHub (ValdikSS/GoodbyeDPI) into %APPDATA%\ShuzukoControl\Tools\goodbyedpi
///   OR runs a user-selected local goodbyedpi.exe.
/// - Supports domain-scoped filtering (--blacklist) so Steam works cleanly without touching Riot/other traffic.
/// - Optionally auto-pauses & unloads WinDivert64.sys ONLY while Riot Vanguard games (Valorant/LoL) run, never on Steam/CS2.
/// </summary>
public sealed class GoodbyeDpiManager : IDisposable
{
    public const string OfficialReleaseTag = "0.2.3rc3";
    public const string OfficialZipUrl =
        "https://github.com/ValdikSS/GoodbyeDPI/releases/download/0.2.3rc3/goodbyedpi-0.2.3rc3-2.zip";

    public static readonly string DefaultToolsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ShuzukoControl", "Tools", "goodbyedpi");

    private readonly object _lock = new();
    private readonly Queue<string> _logLines = new();
    private Process? _proc;
    private bool _desiredRunning;

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                try { return _proc != null && !_proc.HasExited; }
                catch { return false; }
            }
        }
    }

    public bool IsPausedForRiot { get; private set; }
    public string LastError { get; private set; } = string.Empty;
    public string ActiveArgs { get; private set; } = string.Empty;

    public event Action? StateChanged;

    public string ResolveExePath(GoodbyeDpiConfig cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.CustomExePath) && File.Exists(cfg.CustomExePath))
            return cfg.CustomExePath;
        return Path.Combine(DefaultToolsDir, "goodbyedpi.exe");
    }

    public bool IsInstalled(GoodbyeDpiConfig cfg)
    {
        string exe = ResolveExePath(cfg);
        if (!File.Exists(exe)) return false;
        string dir = Path.GetDirectoryName(exe) ?? string.Empty;
        return File.Exists(Path.Combine(dir, "WinDivert.dll")) &&
               File.Exists(Path.Combine(dir, "WinDivert64.sys"));
    }

    public string GetRecentLogs()
    {
        lock (_lock)
            return string.Join(Environment.NewLine, _logLines);
    }

    private void AppendLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_lock)
        {
            _logLines.Enqueue($"[{DateTime.Now:HH:mm:ss}] {line.Trim()}");
            while (_logLines.Count > 60) _logLines.Dequeue();
        }
    }

    public async Task<(bool Ok, string Message)> DownloadOfficialReleaseAsync(
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        try
        {
            Stop(unloadDriver: true, clearDesired: false);
            Directory.CreateDirectory(DefaultToolsDir);
            string tempZip = Path.Combine(DefaultToolsDir, "goodbyedpi_download.zip");

            status?.Report($"Downloading official GoodbyeDPI {OfficialReleaseTag} from GitHub...");
            AppendLog($"Downloading {OfficialZipUrl}");

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ShuzukoControl/1.4");
            using var resp = await http.GetAsync(OfficialZipUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            await using (var fs = File.Create(tempZip))
                await resp.Content.CopyToAsync(fs, ct);

            status?.Report("Extracting x86_64 binaries...");
            int extracted = 0;
            using (var archive = ZipFile.OpenRead(tempZip))
            {
                foreach (var entry in archive.Entries)
                {
                    string norm = entry.FullName.Replace('\\', '/');
                    if (!norm.Contains("/x86_64/", StringComparison.OrdinalIgnoreCase)) continue;
                    string fileName = Path.GetFileName(norm);
                    if (fileName is "goodbyedpi.exe" or "WinDivert.dll" or "WinDivert64.sys")
                    {
                        string dest = Path.Combine(DefaultToolsDir, fileName);
                        entry.ExtractToFile(dest, overwrite: true);
                        extracted++;
                    }
                }
            }

            try { File.Delete(tempZip); } catch { }

            if (extracted < 3)
            {
                LastError = "Official archive did not contain all required x86_64 files.";
                return (false, LastError);
            }

            AppendLog($"Installed official GoodbyeDPI {OfficialReleaseTag} to {DefaultToolsDir}");
            StateChanged?.Invoke();
            return (true, $"Installed GoodbyeDPI {OfficialReleaseTag} cleanly!");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppendLog($"Download error: {ex.Message}");
            return (false, $"Download failed: {ex.Message}");
        }
    }

    public string BuildArguments(GoodbyeDpiConfig cfg, out string? domainListPath)
    {
        domainListPath = null;
        var sb = new StringBuilder();

        string baseArgs = cfg.Preset switch
        {
            GoodbyeDpiPreset.Preset9 => "-9",
            GoodbyeDpiPreset.Preset5 => "-5",
            GoodbyeDpiPreset.Preset6 => "-6",
            GoodbyeDpiPreset.Preset1 => "-1",
            GoodbyeDpiPreset.Custom => string.IsNullOrWhiteSpace(cfg.CustomArguments) ? "-9" : cfg.CustomArguments.Trim(),
            _ => "-9"
        };
        sb.Append(baseArgs);

        if (cfg.UseCloudflareDns && !baseArgs.Contains("--dns-addr", StringComparison.OrdinalIgnoreCase))
        {
            sb.Append(" --dns-addr 1.1.1.1 --dns-port 1253 --dnsv6-addr 2606:4700:4700::1111 --dnsv6-port 1253");
        }

        if (cfg.UseDomainListOnly && !baseArgs.Contains("--blacklist", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(DefaultToolsDir);
            string listPath = Path.Combine(DefaultToolsDir, "shuzuko-domains.txt");
            var lines = (cfg.DomainsText ?? string.Empty)
                .Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(l => !l.StartsWith('#') && l.Contains('.'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (lines.Count > 0)
            {
                File.WriteAllLines(listPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                domainListPath = listPath;
                sb.Append($" --blacklist \"{listPath}\"");
            }
        }

        return sb.ToString();
    }

    public bool Start(GoodbyeDpiConfig cfg)
    {
        lock (_lock)
        {
            _desiredRunning = true;
            IsPausedForRiot = false;

            if (cfg.AutoPauseOnRiotVanguard && IsRiotGameRunning(cfg))
            {
                StopInternal(unloadDriver: true);
                IsPausedForRiot = true;
                AppendLog("Riot Vanguard game is active — GoodbyeDPI paused automatically (will auto-resume when closed).");
                StateChanged?.Invoke();
                return true;
            }

            return StartInternal(cfg);
        }
    }

    private bool StartInternal(GoodbyeDpiConfig cfg)
    {
        StopInternal(unloadDriver: false);

        string exe = ResolveExePath(cfg);
        if (!File.Exists(exe))
        {
            LastError = "goodbyedpi.exe not found. Click Download Official GoodbyeDPI or browse to your folder.";
            AppendLog(LastError);
            StateChanged?.Invoke();
            return false;
        }

        string dir = Path.GetDirectoryName(exe) ?? DefaultToolsDir;
        if (!File.Exists(Path.Combine(dir, "WinDivert64.sys")) || !File.Exists(Path.Combine(dir, "WinDivert.dll")))
        {
            LastError = "WinDivert64.sys / WinDivert.dll missing (check if Windows Defender quarantined them).";
            AppendLog(LastError);
            StateChanged?.Invoke();
            return false;
        }

        string args = BuildArguments(cfg, out _);
        ActiveArgs = args;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) AppendLog(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) AppendLog(e.Data); };
            p.Exited += (_, _) => StateChanged?.Invoke();

            if (!p.Start())
            {
                LastError = "Failed to launch goodbyedpi.exe.";
                return false;
            }

            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _proc = p;
            LastError = string.Empty;
            AppendLog($"Started: goodbyedpi.exe {args}");
            StateChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppendLog($"Start error: {ex.Message}");
            StateChanged?.Invoke();
            return false;
        }
    }

    public void Stop(bool unloadDriver = true, bool clearDesired = true)
    {
        lock (_lock)
        {
            if (clearDesired)
            {
                _desiredRunning = false;
                IsPausedForRiot = false;
            }
            StopInternal(unloadDriver);
            StateChanged?.Invoke();
        }
    }

    private void StopInternal(bool unloadDriver)
    {
        if (_proc != null)
        {
            try
            {
                if (!_proc.HasExited)
                {
                    _proc.Kill(entireProcessTree: true);
                    _proc.WaitForExit(1500);
                }
            }
            catch { }
            finally
            {
                try { _proc.Dispose(); } catch { }
                _proc = null;
            }
            AppendLog("Stopped GoodbyeDPI.");
        }

        // Also ensure no orphaned goodbyedpi.exe holds WinDivert open
        try
        {
            foreach (var p in Process.GetProcessesByName("goodbyedpi"))
            {
                try { p.Kill(); p.WaitForExit(800); } catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        if (unloadDriver)
        {
            UnloadWinDivertDriver();
        }
    }

    private void UnloadWinDivertDriver()
    {
        foreach (string svc in new[] { "WinDivert", "WinDivert14" })
        {
            try
            {
                using var sc = Process.Start(new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = $"stop {svc}",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                sc?.WaitForExit(2000);
            }
            catch { }
        }
    }

    public static bool IsRiotGameRunning(GoodbyeDpiConfig cfg)
    {
        if (string.IsNullOrWhiteSpace(cfg.RiotProcessNames)) return false;
        var names = cfg.RiotProcessNames.Split(new[] { ',', ';' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var raw in names)
        {
            string procName = raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? raw[..^4] : raw;
            if (string.IsNullOrWhiteSpace(procName)) continue;
            try
            {
                if (Process.GetProcessesByName(procName).Length > 0)
                    return true;
            }
            catch { }
        }
        return false;
    }

    public void EvaluateRiotVanguardAutoPause(GoodbyeDpiConfig cfg)
    {
        lock (_lock)
        {
            if (!_desiredRunning || !cfg.AutoPauseOnRiotVanguard)
            {
                if (IsPausedForRiot && !cfg.AutoPauseOnRiotVanguard && _desiredRunning)
                {
                    IsPausedForRiot = false;
                    StartInternal(cfg);
                }
                return;
            }

            bool riotRunning = IsRiotGameRunning(cfg);
            if (riotRunning && !IsPausedForRiot)
            {
                StopInternal(unloadDriver: true);
                IsPausedForRiot = true;
                AppendLog("Detected Riot Vanguard game — paused GoodbyeDPI & unloaded WinDivert64.sys cleanly.");
                StateChanged?.Invoke();
            }
            else if (!riotRunning && IsPausedForRiot)
            {
                IsPausedForRiot = false;
                AppendLog("Riot game exited — resuming GoodbyeDPI automatically.");
                StartInternal(cfg);
            }
        }
    }

    public void Dispose()
    {
        Stop(unloadDriver: true, clearDesired: true);
    }
}
