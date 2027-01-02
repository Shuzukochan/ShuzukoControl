using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// External Real-Time RVC v2 AI Voice Changer runtime & sidecar controller.
/// Keeps ShuzukoControl-Setup.exe lightweight (~59 MB) while downloading standalone Python 3.11 +
/// PyTorch CUDA 12.8 (native RTX 50-series Blackwell sm_120) + ContentVec768 + starter female RVC v2 models
/// on demand into %APPDATA%\ShuzukoControl\Tools\VoiceAI.
/// </summary>
public sealed class VoiceAiManager : IDisposable
{
    public const string PythonStandaloneUrl =
        "https://github.com/astral-sh/python-build-standalone/releases/download/20261215/cpython-3.11.18%2B20261215-x86_64-pc-windows-msvc-install_only.tar.gz";

    public const string ContentVecConfigUrl =
        "https://huggingface.co/lengyue233/content-vec-best/resolve/main/config.json";

    public const string ContentVecModelUrl =
        "https://huggingface.co/lengyue233/content-vec-best/resolve/main/pytorch_model.bin";

    public const string VbCableZipUrl =
        "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip";

    public static readonly IReadOnlyList<StarterVoiceModelInfo> StarterModels = new List<StarterVoiceModelInfo>
    {
        new(
            "Kurumi_VN",
            "Kurumi Nữ Việt (RVC VN)",
            "53 MB",
            "https://huggingface.co/Uchiha2026/Kurumi-RVC-v2-VietNamese/resolve/main/Kurumi.pth",
            "Giọng nữ train tiếng Việt chuẩn dấu (Apache-2.0)",
            "Vietnamese-trained female voice (Apache-2.0)"
        ),
        new(
            "Female_1",
            "Female Natural (US)",
            "55 MB",
            "https://huggingface.co/Wismut/RVC_US_Female_1/resolve/main/Female_1.pth",
            "Giọng nữ tự nhiên, nói chuyện rõ cho CS2 & Discord",
            "Natural female voice, realistic for CS2 & Discord"
        ),
        new(
            "Shiroko",
            "Shiroko (Anime Cute)",
            "94 MB",
            "https://huggingface.co/LX1560/rvc-anime/resolve/main/Shiroko.zip",
            "Giọng nữ anime dễ thương (kèm file .index)",
            "Cute anime female voice (includes .index)"
        ),
        new(
            "Girlfriend",
            "Girlfriend Soft",
            "174 MB",
            "https://huggingface.co/rvc-modils/femalemodels/resolve/main/girlfriend.zip",
            "Giọng nữ ngọt ngào, mềm mại (kèm file .index)",
            "Soft & sweet female voice (includes .index)"
        )
    };

    public static readonly string ToolsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ShuzukoControl", "Tools", "VoiceAI");

    public static string PythonExePath => Path.Combine(ToolsDir, "python", "python.exe");
    public static string ContentVecDir => Path.Combine(ToolsDir, "contentvec");
    public static string ModelsDir => Path.Combine(ToolsDir, "models");
    public static string VbCableDir => Path.Combine(ToolsDir, "vbcable");
    public static string EngineReadyMarker => Path.Combine(ToolsDir, ".engine_cu128_ready");

    private readonly object _lock = new();
    private readonly Queue<string> _logs = new();
    private Process? _serverProc;
    private Task<bool>? _startingTask;
    private TaskCompletionSource<bool>? _readyTcs;
    private TaskCompletionSource<bool>? _modelLoadedTcs;
    private TaskCompletionSource<bool>? _devicesTcs;
    private TaskCompletionSource<bool>? _startedTcs;

    public VoiceAiLiveStats Stats { get; } = new();
    public List<VoiceAudioDeviceInfo> InputDevices { get; private set; } = new();
    public List<VoiceAudioDeviceInfo> OutputDevices { get; private set; } = new();
    public bool IsInstalling { get; private set; }
    public string LastError { get; private set; } = string.Empty;

    public event Action? StateChanged;
    public event Action<VoiceAiLiveStats>? LiveStatsUpdated;
    public event Action? DevicesUpdated;
    public event Action<string>? LogAppended;

    public bool IsPythonInstalled() => File.Exists(PythonExePath);
    public bool IsEngineReady() => File.Exists(PythonExePath) && File.Exists(EngineReadyMarker);
    public bool IsContentVecInstalled() =>
        File.Exists(Path.Combine(ContentVecDir, "config.json")) &&
        File.Exists(Path.Combine(ContentVecDir, "pytorch_model.bin"));

    public bool IsVbCableInstalled(WindowsAudioSwitcher audioSwitcher)
    {
        try
        {
            var playback = audioSwitcher.GetPlaybackDevices();
            if (playback.Any(d => d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase) ||
                                  d.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)))
                return true;

            var capture = audioSwitcher.GetCaptureDevices();
            return capture.Any(d => d.Name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase) ||
                                    d.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    public string GetRecentLogs()
    {
        lock (_lock)
            return string.Join(Environment.NewLine, _logs);
    }

    private void AppendLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        string stamped = $"[{DateTime.Now:HH:mm:ss}] {line.Trim()}";
        lock (_lock)
        {
            _logs.Enqueue(stamped);
            while (_logs.Count > 120) _logs.Dequeue();
        }
        try
        {
            Directory.CreateDirectory(ToolsDir);
            File.AppendAllText(Path.Combine(ToolsDir, "voice_ai.log"), stamped + Environment.NewLine);
        }
        catch { }
        LogAppended?.Invoke(stamped);
    }

    public List<VoiceModelEntry> ScanLocalModels()
    {
        var list = new List<VoiceModelEntry>();
        try
        {
            Directory.CreateDirectory(ModelsDir);
            var pthFiles = Directory.GetFiles(ModelsDir, "*.pth", SearchOption.AllDirectories)
                .OrderBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase);

            foreach (var pth in pthFiles)
            {
                string dir = Path.GetDirectoryName(pth) ?? ModelsDir;
                string stem = Path.GetFileNameWithoutExtension(pth);
                string idx = string.Empty;

                // Match index file in same folder first
                var sameDirIndexes = Directory.GetFiles(dir, "*.index", SearchOption.TopDirectoryOnly);
                if (sameDirIndexes.Length > 0)
                {
                    idx = sameDirIndexes.FirstOrDefault(f =>
                              Path.GetFileName(f).Contains(stem, StringComparison.OrdinalIgnoreCase))
                          ?? sameDirIndexes[0];
                }

                string display = dir.Equals(ModelsDir, StringComparison.OrdinalIgnoreCase)
                    ? stem
                    : $"{Path.GetFileName(dir)} / {stem}";

                list.Add(new VoiceModelEntry
                {
                    Name = display,
                    PthPath = pth,
                    IndexPath = idx
                });
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Scan models error: {ex.Message}");
        }
        return list;
    }

    public (bool Ok, string Message, string? ImportedPth) ImportLocalModelFile(string sourcePath)
    {
        try
        {
            if (!File.Exists(sourcePath))
                return (false, "File not found.", null);

            Directory.CreateDirectory(ModelsDir);
            string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            string stem = SanitizeFolderName(Path.GetFileNameWithoutExtension(sourcePath));

            if (ext == ".pth")
            {
                string dest = Path.Combine(ModelsDir, Path.GetFileName(sourcePath));
                File.Copy(sourcePath, dest, overwrite: true);
                AppendLog($"Imported voice model: {dest}");
                return (true, $"Imported {Path.GetFileName(dest)}", dest);
            }
            if (ext == ".index")
            {
                string dest = Path.Combine(ModelsDir, Path.GetFileName(sourcePath));
                File.Copy(sourcePath, dest, overwrite: true);
                AppendLog($"Imported index file: {dest}");
                return (true, $"Imported {Path.GetFileName(dest)}", null);
            }
            if (ext == ".zip")
            {
                string targetDir = Path.Combine(ModelsDir, stem);
                Directory.CreateDirectory(targetDir);
                string? foundPth = ExtractRvcZip(sourcePath, targetDir);
                if (foundPth == null)
                    return (false, "No .pth model file found inside the ZIP archive.", null);
                AppendLog($"Extracted ZIP voice model to {targetDir}");
                return (true, $"Imported {Path.GetFileName(foundPth)}", foundPth);
            }

            return (false, "Please select a .pth, .index, or .zip RVC v2 voice model.", null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, null);
        }
    }

    private static string? ExtractRvcZip(string zipPath, string targetDir)
    {
        string? firstPth = null;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            string ext = Path.GetExtension(entry.Name).ToLowerInvariant();
            if (ext is ".pth" or ".index")
            {
                string dest = Path.Combine(targetDir, Path.GetFileName(entry.Name));
                entry.ExtractToFile(dest, overwrite: true);
                if (ext == ".pth" && firstPth == null)
                    firstPth = dest;
            }
        }
        return firstPth;
    }

    private static string SanitizeFolderName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "VoiceModel" : clean;
    }

    private async Task DownloadFileAsync(string url, string destPath, IProgress<string>? status, IProgress<int>? pct, int basePct, int spanPct, string label, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        string tmp = destPath + ".part";
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ShuzukoControl/1.5");

        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long? total = resp.Content.Headers.ContentLength;

        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(tmp))
        {
            byte[] buf = new byte[128 * 1024];
            long readTotal = 0;
            DateTime lastReport = DateTime.MinValue;

            while (true)
            {
                int n = await src.ReadAsync(buf, ct);
                if (n <= 0) break;
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                readTotal += n;

                if ((DateTime.UtcNow - lastReport).TotalMilliseconds >= 250)
                {
                    lastReport = DateTime.UtcNow;
                    if (total.HasValue && total.Value > 0)
                    {
                        double frac = (double)readTotal / total.Value;
                        int curPct = basePct + (int)(frac * spanPct);
                        pct?.Report(Math.Clamp(curPct, 0, 100));
                        status?.Report($"{label}: {readTotal / 1048576.0:0.0} / {total.Value / 1048576.0:0.0} MB ({frac * 100:0}%)");
                    }
                    else
                    {
                        status?.Report($"{label}: {readTotal / 1048576.0:0.0} MB...");
                    }
                }
            }
        }

        File.Move(tmp, destPath, overwrite: true);
    }

    private async Task<int> RunHiddenProcessAsync(string fileName, string arguments, string workDir, IProgress<string>? status, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PIP_DISABLE_PIP_VERSION_CHECK"] = "1";

        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            AppendLog(e.Data);
            if (e.Data.StartsWith("Downloading ", StringComparison.OrdinalIgnoreCase) ||
                e.Data.StartsWith("Collecting ", StringComparison.OrdinalIgnoreCase) ||
                e.Data.StartsWith("Installing ", StringComparison.OrdinalIgnoreCase) ||
                e.Data.StartsWith("Successfully ", StringComparison.OrdinalIgnoreCase))
            {
                status?.Report(e.Data.Trim());
            }
        };
        p.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                AppendLog(e.Data);
        };

        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        await p.WaitForExitAsync(ct);
        return p.ExitCode;
    }

    public async Task<(bool Ok, string Message)> InstallEngineAsync(
        IProgress<string>? status = null,
        IProgress<int>? pct = null,
        CancellationToken ct = default)
    {
        if (IsInstalling)
            return (false, "Installation already in progress.");

        IsInstalling = true;
        StateChanged?.Invoke();

        try
        {
            StopServer();
            Directory.CreateDirectory(ToolsDir);
            Directory.CreateDirectory(ContentVecDir);
            Directory.CreateDirectory(ModelsDir);

            // Step 1: Standalone Python 3.11 (49 MB)
            if (!IsPythonInstalled())
            {
                string tarPath = Path.Combine(ToolsDir, "python311.tar.gz");
                AppendLog("Step 1/4: Downloading standalone Python 3.11...");
                await DownloadFileAsync(PythonStandaloneUrl, tarPath, status, pct, 0, 12, "Python 3.11", ct);

                status?.Report("Extracting Python 3.11...");
                pct?.Report(14);
                int tarCode = await RunHiddenProcessAsync("tar.exe", $"-xzf \"{tarPath}\" -C \"{ToolsDir}\"", ToolsDir, status, ct);
                try { File.Delete(tarPath); } catch { }
                if (tarCode != 0 || !IsPythonInstalled())
                    throw new Exception("Failed to extract standalone Python 3.11.");
            }
            pct?.Report(18);

            // Step 2: PyTorch CUDA 12.8 (RTX 5060 Ti Blackwell sm_120 native) + RVC deps
            if (!File.Exists(EngineReadyMarker))
            {
                AppendLog("Step 2/4: Installing PyTorch CUDA 12.8 (RTX 5060 Ti Blackwell support)...");
                status?.Report("Installing PyTorch CUDA 12.8 (~2.5 GB, one-time)...");
                pct?.Report(22);

                int code = await RunHiddenProcessAsync(
                    PythonExePath,
                    "-m pip install --no-warn-script-location torch torchaudio --index-url https://download.pytorch.org/whl/cu128",
                    ToolsDir, status, ct);
                if (code != 0)
                    throw new Exception("pip install torch CUDA 12.8 failed (see log).");

                pct?.Report(62);
                AppendLog("Installing RVC v2 audio & pitch dependencies (transformers, torchfcpe, sounddevice, scipy)...");
                status?.Report("Installing transformers, torchfcpe, sounddevice, scipy...");
                code = await RunHiddenProcessAsync(
                    PythonExePath,
                    "-m pip install --no-warn-script-location numpy scipy sounddevice transformers torchfcpe",
                    ToolsDir, status, ct);
                if (code != 0)
                    throw new Exception("pip install RVC dependencies failed (see log).");

                // Optional FAISS for .index timbre blending (best-effort)
                pct?.Report(72);
                status?.Report("Installing optional FAISS index engine...");
                await RunHiddenProcessAsync(
                    PythonExePath,
                    "-m pip install --no-warn-script-location faiss-cpu",
                    ToolsDir, status, ct);

                File.WriteAllText(EngineReadyMarker, DateTime.UtcNow.ToString("O"));
            }
            pct?.Report(76);

            // Step 3: ContentVec768 base model (378 MB)
            if (!IsContentVecInstalled())
            {
                AppendLog("Step 3/4: Downloading ContentVec768 speech encoder...");
                await DownloadFileAsync(ContentVecConfigUrl, Path.Combine(ContentVecDir, "config.json"), status, pct, 76, 1, "ContentVec config", ct);
                await DownloadFileAsync(ContentVecModelUrl, Path.Combine(ContentVecDir, "pytorch_model.bin"), status, pct, 77, 15, "ContentVec768", ct);
            }
            pct?.Report(92);

            // Step 4: Starter natural female RVC v2 model (55 MB) if none installed yet
            if (ScanLocalModels().Count == 0)
            {
                var starter = StarterModels[0];
                AppendLog($"Step 4/4: Downloading starter female voice ({starter.DisplayName})...");
                string dest = Path.Combine(ModelsDir, "Female_1.pth");
                await DownloadFileAsync(starter.Url, dest, status, pct, 92, 8, starter.DisplayName, ct);
            }

            pct?.Report(100);
            AppendLog("AI Voice Engine installation complete!");
            return (true, "AI Engine (CUDA 12.8 + ContentVec768 + Female Voice) installed!");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppendLog($"Install error: {ex.Message}");
            return (false, ex.Message);
        }
        finally
        {
            IsInstalling = false;
            StateChanged?.Invoke();
        }
    }

    public async Task<(bool Ok, string Message, string? PthPath)> DownloadStarterModelAsync(
        StarterVoiceModelInfo model,
        IProgress<string>? status = null,
        IProgress<int>? pct = null,
        CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(ModelsDir);
            bool isZip = model.Url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

            if (isZip)
            {
                string tmpZip = Path.Combine(ModelsDir, $"{model.Id}.zip");
                AppendLog($"Downloading {model.DisplayName} ({model.SizeLabel})...");
                await DownloadFileAsync(model.Url, tmpZip, status, pct, 0, 90, model.DisplayName, ct);
                status?.Report($"Extracting {model.DisplayName}...");
                string folder = Path.Combine(ModelsDir, SanitizeFolderName(model.Id));
                Directory.CreateDirectory(folder);
                string? pth = ExtractRvcZip(tmpZip, folder);
                try { File.Delete(tmpZip); } catch { }
                pct?.Report(100);
                if (pth == null)
                    return (false, "ZIP archive did not contain a .pth file.", null);
                AppendLog($"Installed voice model: {pth}");
                return (true, $"Downloaded {model.DisplayName}!", pth);
            }
            else
            {
                string dest = Path.Combine(ModelsDir, $"{SanitizeFolderName(model.Id)}.pth");
                AppendLog($"Downloading {model.DisplayName} ({model.SizeLabel})...");
                await DownloadFileAsync(model.Url, dest, status, pct, 0, 100, model.DisplayName, ct);
                AppendLog($"Installed voice model: {dest}");
                return (true, $"Downloaded {model.DisplayName}!", dest);
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppendLog($"Model download failed: {ex.Message}");
            return (false, ex.Message, null);
        }
    }

    public async Task<(bool Ok, string Message)> InstallVbCableAsync(IProgress<string>? status = null, CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(VbCableDir);
            string zipPath = Path.Combine(VbCableDir, "VBCABLE_Driver_Pack45.zip");

            AppendLog("Downloading official VB-Cable Virtual Audio Cable...");
            await DownloadFileAsync(VbCableZipUrl, zipPath, status, null, 0, 100, "VB-Cable Driver", ct);

            status?.Report("Extracting VB-Cable installer...");
            ZipFile.ExtractToDirectory(zipPath, VbCableDir, overwriteFiles: true);
            try { File.Delete(zipPath); } catch { }

            string setupExe = Path.Combine(VbCableDir, "VBCABLE_Setup_x64.exe");
            if (!File.Exists(setupExe))
                return (false, "VBCABLE_Setup_x64.exe not found after extraction.");

            AppendLog("Launching official VBCABLE_Setup_x64.exe...");
            Process.Start(new ProcessStartInfo
            {
                FileName = setupExe,
                WorkingDirectory = VbCableDir,
                UseShellExecute = true,
                Verb = "runas"
            });

            return (true, "Launched VB-Cable Setup! Click 'Install Driver', then refresh devices in Shuzuko Control.");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppendLog($"VB-Cable install error: {ex.Message}");
            return (false, ex.Message);
        }
    }

    // ==================== SIDECAR PYTHON IPC ====================

    public bool IsServerRunning
    {
        get
        {
            lock (_lock)
            {
                try { return _serverProc != null && !_serverProc.HasExited; }
                catch { return false; }
            }
        }
    }

    public Task<bool> EnsureServerRunningAsync(int timeoutMs = 120000)
    {
        if (IsServerRunning && Stats.ServerReady)
            return Task.FromResult(true);

        lock (_lock)
        {
            if (IsServerRunning && Stats.ServerReady)
                return Task.FromResult(true);
            if (_startingTask != null && !_startingTask.IsCompleted)
                return _startingTask;

            _startingTask = StartServerCoreAsync(timeoutMs);
            return _startingTask;
        }
    }

    private async Task<bool> StartServerCoreAsync(int timeoutMs)
    {
        if (!IsEngineReady())
        {
            LastError = "AI Engine is not installed yet.";
            return false;
        }

        string scriptPath = Path.Combine(AppContext.BaseDirectory, "VoiceAI", "rvc_realtime_server.py");
        if (!File.Exists(scriptPath))
        {
            LastError = $"Missing VoiceAI script: {scriptPath}";
            AppendLog(LastError);
            return false;
        }

        TaskCompletionSource<bool> readyTcs;
        lock (_lock)
        {
            StopServerInternal();
            readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _readyTcs = readyTcs;

            var psi = new ProcessStartInfo
            {
                FileName = PythonExePath,
                Arguments = $"-u \"{scriptPath}\" \"{ToolsDir}\"",
                WorkingDirectory = Path.GetDirectoryName(scriptPath) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.Environment["PYTHONUTF8"] = "1";
            psi.Environment["HF_HUB_OFFLINE"] = "1";
            psi.Environment["TRANSFORMERS_OFFLINE"] = "1";

            string lastStderr = string.Empty;
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) HandleServerLine(e.Data); };
            p.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    lastStderr = e.Data.Trim();
                    AppendLog($"[py] {e.Data}");
                }
            };
            p.Exited += (_, _) =>
            {
                Stats.ServerReady = false;
                Stats.ModelLoaded = false;
                Stats.IsStreaming = false;
                if (!string.IsNullOrWhiteSpace(lastStderr) && string.IsNullOrWhiteSpace(LastError))
                    LastError = $"Python exited: {lastStderr}";
                _readyTcs?.TrySetResult(false);
                _modelLoadedTcs?.TrySetResult(false);
                _devicesTcs?.TrySetResult(false);
                _startedTcs?.TrySetResult(false);
                AppendLog("Voice AI engine process exited.");
                StateChanged?.Invoke();
            };

            if (!p.Start())
            {
                LastError = "Failed to start Python Voice AI server.";
                return false;
            }

            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _serverProc = p;
        }

        AppendLog("Starting Voice AI sidecar...");
        var completed = await Task.WhenAny(readyTcs.Task, Task.Delay(timeoutMs));
        if (completed == readyTcs.Task && readyTcs.Task.Result)
            return true;

        if (completed == readyTcs.Task)
        {
            if (string.IsNullOrWhiteSpace(LastError))
                LastError = "Voice AI Python process exited before ready (see log below).";
        }
        else
        {
            LastError = "Timed out waiting for Voice AI server to initialize.";
        }
        AppendLog(LastError);
        return false;
    }

    private void SendCommand(object payload)
    {
        lock (_lock)
        {
            if (_serverProc == null || _serverProc.HasExited) return;
            try
            {
                string json = JsonSerializer.Serialize(payload);
                _serverProc.StandardInput.WriteLine(json);
                _serverProc.StandardInput.Flush();
            }
            catch (Exception ex)
            {
                AppendLog($"IPC send error: {ex.Message}");
            }
        }
    }

    public async Task<bool> RefreshDevicesAsync()
    {
        if (!await EnsureServerRunningAsync()) return false;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _devicesTcs = tcs;
        SendCommand(new { cmd = "list_devices" });
        var done = await Task.WhenAny(tcs.Task, Task.Delay(6000));
        return done == tcs.Task && tcs.Task.Result;
    }

    public async Task<(bool Ok, string Message)> LoadModelAsync(string pthPath, string indexPath = "")
    {
        if (string.IsNullOrWhiteSpace(pthPath) || !File.Exists(pthPath))
            return (false, "Voice model (.pth) file not found.");

        if (!IsContentVecInstalled())
            return (false, "ContentVec768 base model is missing. Click Install AI Engine first.");

        if (!await EnsureServerRunningAsync())
            return (false, string.IsNullOrWhiteSpace(LastError) ? "Failed to start AI Engine." : LastError);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _modelLoadedTcs = tcs;
        LastError = string.Empty;
        AppendLog($"Loading voice model: {Path.GetFileName(pthPath)}...");
        SendCommand(new { cmd = "load_model", pth = pthPath, index = indexPath ?? string.Empty });

        var done = await Task.WhenAny(tcs.Task, Task.Delay(180000));
        if (done == tcs.Task && tcs.Task.Result)
            return (true, $"Loaded {Path.GetFileNameWithoutExtension(pthPath)} onto {Stats.GpuName}!");

        return (false, string.IsNullOrWhiteSpace(LastError) ? "Model load timed out." : LastError);
    }

    public async Task<(bool Ok, string Message)> StartStreamingAsync(VoiceAiConfig cfg, int inputDevIdx, int outputDevIdx, int? monitorDevIdx)
    {
        if (!await EnsureServerRunningAsync())
            return (false, string.IsNullOrWhiteSpace(LastError) ? "AI Engine failed to start." : LastError);

        if (!Stats.ModelLoaded || !string.Equals(Stats.LoadedModelPath, cfg.SelectedModelPath, StringComparison.OrdinalIgnoreCase))
        {
            var (okLoad, loadMsg) = await LoadModelAsync(cfg.SelectedModelPath, cfg.SelectedIndexPath);
            if (!okLoad) return (false, loadMsg);
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _startedTcs = tcs;
        LastError = string.Empty;

        SendCommand(new
        {
            cmd = "start",
            input_dev = inputDevIdx,
            output_dev = outputDevIdx,
            monitor_dev = monitorDevIdx,
            pitch = cfg.PitchSemitones,
            index_rate = cfg.IndexRate,
            noise_gate_db = cfg.NoiseGateDb,
            output_gain = cfg.OutputGain,
            bypass = cfg.Bypass,
            chunk_ms = cfg.ChunkMs,
            extra_ms = Math.Max(1100, cfg.ExtraMs)
        });

        var done = await Task.WhenAny(tcs.Task, Task.Delay(10000));
        if (done == tcs.Task && tcs.Task.Result)
            return (true, "Real-time AI voice conversion started!");

        return (false, string.IsNullOrWhiteSpace(LastError) ? "Failed to open audio streams." : LastError);
    }

    public void UpdateLiveParams(VoiceAiConfig cfg)
    {
        Stats.IsBypassed = cfg.Bypass;
        if (!IsServerRunning) return;
        SendCommand(new
        {
            cmd = "update",
            pitch = cfg.PitchSemitones,
            index_rate = cfg.IndexRate,
            noise_gate_db = cfg.NoiseGateDb,
            output_gain = cfg.OutputGain,
            bypass = cfg.Bypass
        });
        StateChanged?.Invoke();
    }

    public void ToggleBypass(VoiceAiConfig cfg)
    {
        cfg.Bypass = !cfg.Bypass;
        UpdateLiveParams(cfg);
    }

    public void StopStreaming()
    {
        if (IsServerRunning)
            SendCommand(new { cmd = "stop" });
        Stats.IsStreaming = false;
        Stats.InputDb = -80;
        Stats.OutputDb = -80;
        StateChanged?.Invoke();
    }

    public void StopServer()
    {
        lock (_lock)
            StopServerInternal();
        StateChanged?.Invoke();
    }

    private void StopServerInternal()
    {
        if (_serverProc != null)
        {
            try
            {
                if (!_serverProc.HasExited)
                {
                    try
                    {
                        _serverProc.StandardInput.WriteLine("{\"cmd\":\"quit\"}");
                        _serverProc.StandardInput.Flush();
                    }
                    catch { }
                    if (!_serverProc.WaitForExit(1200))
                        _serverProc.Kill(entireProcessTree: true);
                }
            }
            catch { }
            finally
            {
                try { _serverProc.Dispose(); } catch { }
                _serverProc = null;
            }
        }
        Stats.ServerReady = false;
        Stats.ModelLoaded = false;
        Stats.IsStreaming = false;
    }

    private void HandleServerLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            string ev = root.TryGetProperty("event", out var evProp) ? evProp.GetString() ?? "" : "";

            switch (ev)
            {
                case "ready":
                    Stats.ServerReady = true;
                    Stats.GpuName = root.TryGetProperty("gpu", out var gp) ? gp.GetString() ?? "CUDA 12.8" : "CUDA 12.8";
                    Stats.TorchVersion = root.TryGetProperty("torch", out var tv) ? tv.GetString() ?? "" : "";
                    AppendLog($"Voice AI Sidecar Ready ({Stats.GpuName})");
                    _readyTcs?.TrySetResult(true);
                    StateChanged?.Invoke();
                    break;

                case "gpu_ready":
                    Stats.GpuName = root.TryGetProperty("gpu", out var ggp) ? ggp.GetString() ?? "CPU" : "CPU";
                    Stats.TorchVersion = root.TryGetProperty("torch", out var gtv) ? gtv.GetString() ?? "" : "";
                    AppendLog($"GPU Initialized: {Stats.GpuName} (PyTorch {Stats.TorchVersion})");
                    StateChanged?.Invoke();
                    break;

                case "devices":
                    InputDevices = ParseDeviceArray(root, "inputs");
                    OutputDevices = ParseDeviceArray(root, "outputs");
                    _devicesTcs?.TrySetResult(true);
                    DevicesUpdated?.Invoke();
                    break;

                case "model_loaded":
                    Stats.ModelLoaded = true;
                    Stats.LoadedModelPath = root.TryGetProperty("pth", out var pthP) ? pthP.GetString() ?? "" : "";
                    double loadMs = root.TryGetProperty("load_ms", out var lm) ? lm.GetDouble() : 0;
                    string ver = root.TryGetProperty("version", out var vp) ? vp.GetString() ?? "v2" : "v2";
                    bool hasIdx = root.TryGetProperty("has_index", out var hi) && hi.GetBoolean();
                    AppendLog($"Voice loaded ({ver}, index={hasIdx}) in {loadMs:0} ms!");
                    _modelLoadedTcs?.TrySetResult(true);
                    StateChanged?.Invoke();
                    break;

                case "started":
                    Stats.IsStreaming = true;
                    int chunk = root.TryGetProperty("chunk_ms", out var cm) ? cm.GetInt32() : 160;
                    AppendLog($"Real-time Voice Changer ACTIVE (chunk {chunk} ms).");
                    _startedTcs?.TrySetResult(true);
                    StateChanged?.Invoke();
                    break;

                case "stopped":
                    Stats.IsStreaming = false;
                    Stats.InputDb = -80;
                    Stats.OutputDb = -80;
                    StateChanged?.Invoke();
                    break;

                case "status":
                    Stats.IsStreaming = root.TryGetProperty("running", out var rp) && rp.GetBoolean();
                    Stats.InferMs = root.TryGetProperty("infer_ms", out var im) ? im.GetDouble() : 0;
                    Stats.InputDb = root.TryGetProperty("input_db", out var idb) ? idb.GetDouble() : -80;
                    Stats.OutputDb = root.TryGetProperty("output_db", out var odb) ? odb.GetDouble() : -80;
                    Stats.IsBypassed = root.TryGetProperty("bypass", out var bp) && bp.GetBoolean();
                    LiveStatsUpdated?.Invoke(Stats);
                    break;

                case "log":
                    if (root.TryGetProperty("msg", out var logMsg))
                        AppendLog(logMsg.GetString() ?? "");
                    break;

                case "error":
                    string err = root.TryGetProperty("msg", out var errMsg) ? errMsg.GetString() ?? "Unknown error" : "Unknown error";
                    LastError = err;
                    AppendLog($"ERROR: {err}");
                    _modelLoadedTcs?.TrySetResult(false);
                    _startedTcs?.TrySetResult(false);
                    StateChanged?.Invoke();
                    break;
            }
        }
        catch
        {
            AppendLog(line);
        }
    }

    private static List<VoiceAudioDeviceInfo> ParseDeviceArray(JsonElement root, string propName)
    {
        var list = new List<VoiceAudioDeviceInfo>();
        if (!root.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var el in arr.EnumerateArray())
        {
            list.Add(new VoiceAudioDeviceInfo
            {
                Index = el.TryGetProperty("index", out var i) ? i.GetInt32() : 0,
                Name = el.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                SampleRate = el.TryGetProperty("sr", out var s) ? s.GetInt32() : 48000,
                InputChannels = el.TryGetProperty("in_ch", out var ic) ? ic.GetInt32() : 0,
                OutputChannels = el.TryGetProperty("out_ch", out var oc) ? oc.GetInt32() : 0
            });
        }
        return list;
    }

    public void Dispose()
    {
        StopServer();
    }
}
