namespace ShuzukoControl.Core.Models;

public sealed class VoiceAiConfig
{
    public string SelectedModelPath { get; set; } = string.Empty;
    public string SelectedIndexPath { get; set; } = string.Empty;
    public string InputDeviceName { get; set; } = string.Empty;
    public string OutputDeviceName { get; set; } = string.Empty;
    public string MonitorDeviceName { get; set; } = string.Empty;
    public bool EnableMonitor { get; set; } = false;
    public int PitchSemitones { get; set; } = 9;       // +8..+10 = Natural Vietnamese Male -> Female
    public double IndexRate { get; set; } = 0.50;      // 0.0 .. 1.0
    public int NoiseGateDb { get; set; } = -52;        // -65 .. -15 dB (gentle so soft Vietnamese syllables stay intact)
    public int ChunkMs { get; set; } = 160;            // 120 / 160 / 240 ms
    public int ExtraMs { get; set; } = 1100;           // Rich 1.1s context window for smooth Vietnamese tones
    public double OutputGain { get; set; } = 1.0;      // 0.5 .. 2.0
    public bool Bypass { get; set; } = false;          // Quick switch Female <-> Real voice
}

public sealed class VoiceAudioDeviceInfo
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public int SampleRate { get; set; } = 48000;
    public int InputChannels { get; set; }
    public int OutputChannels { get; set; }

    public override string ToString() => Name;
}

public sealed class VoiceModelEntry
{
    public string Name { get; set; } = string.Empty;
    public string PthPath { get; set; } = string.Empty;
    public string IndexPath { get; set; } = string.Empty;
    public bool HasIndex => !string.IsNullOrWhiteSpace(IndexPath) && File.Exists(IndexPath);

    public override string ToString() => HasIndex ? $"{Name} (+index)" : Name;
}

public sealed class VoiceAiLiveStats
{
    public bool ServerReady { get; set; }
    public bool ModelLoaded { get; set; }
    public string LoadedModelPath { get; set; } = string.Empty;
    public bool IsStreaming { get; set; }
    public bool IsBypassed { get; set; }
    public double InferMs { get; set; }
    public double InputDb { get; set; } = -80.0;
    public double OutputDb { get; set; } = -80.0;
    public string GpuName { get; set; } = string.Empty;
    public string TorchVersion { get; set; } = string.Empty;
}

public sealed record StarterVoiceModelInfo(string Id, string DisplayName, string SizeLabel, string Url, string DescriptionVi, string DescriptionEn);
