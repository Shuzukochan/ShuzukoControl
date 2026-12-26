namespace ShuzukoControl.Core.Models;

public enum TempSource
{
    Cpu,
    Gpu,
    Liquid,
    MaxCpuGpu
}

public enum FanControlMode
{
    Auto,
    Fixed,
    Curve
}

public sealed class CurvePoint
{
    public float TempC { get; set; }
    public float DutyPercent { get; set; }

    public CurvePoint() { }
    public CurvePoint(float tempC, float dutyPercent)
    {
        TempC = tempC;
        DutyPercent = dutyPercent;
    }
}

public sealed class FanChannelConfig
{
    public string ChannelId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public FanControlMode Mode { get; set; } = FanControlMode.Curve;
    public TempSource Source { get; set; } = TempSource.Cpu;
    public int FixedDuty { get; set; } = 50;
    public List<CurvePoint> CurvePoints { get; set; } = new()
    {
        new(30, 30),
        new(45, 45),
        new(60, 65),
        new(75, 85),
        new(85, 100)
    };

    public int EvaluateDuty(float currentTemp, int minDuty = 0, int maxDuty = 100)
    {
        if (Mode == FanControlMode.Fixed)
            return Math.Clamp(FixedDuty, minDuty, maxDuty);

        if (CurvePoints == null || CurvePoints.Count == 0)
            return Math.Clamp(50, minDuty, maxDuty);

        var sorted = CurvePoints.OrderBy(p => p.TempC).ToList();
        if (currentTemp <= sorted[0].TempC)
            return Math.Clamp((int)Math.Round(sorted[0].DutyPercent), minDuty, maxDuty);
        if (currentTemp >= sorted[^1].TempC)
            return Math.Clamp((int)Math.Round(sorted[^1].DutyPercent), minDuty, maxDuty);

        for (int i = 0; i < sorted.Count - 1; i++)
        {
            var a = sorted[i];
            var b = sorted[i + 1];
            if (currentTemp >= a.TempC && currentTemp <= b.TempC)
            {
                float span = Math.Max(0.01f, b.TempC - a.TempC);
                float t = (currentTemp - a.TempC) / span;
                float duty = a.DutyPercent + t * (b.DutyPercent - a.DutyPercent);
                return Math.Clamp((int)Math.Round(duty), minDuty, maxDuty);
            }
        }

        return Math.Clamp(50, minDuty, maxDuty);
    }
}
