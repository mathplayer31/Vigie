using System.Collections.Concurrent;
using LibreHardwareMonitor.Hardware;

namespace Vigie;

/// <summary>Calcule les courbes et applique les réglages de tous les ventilateurs à chaque échantillon (thread d'échantillonnage).</summary>
static class FanService
{
    public const string GpuId = "gpu";

    /// <summary>GPU pilotable (ouvert par l'onglet Overclocking GPU, en admin uniquement).</summary>
    public static volatile IGpuOc? Gpu;
    /// <summary>Dernière valeur de chaque courbe (%), pour l'affichage.</summary>
    public static volatile IReadOnlyDictionary<string, double> Values = new Dictionary<string, double>();
    /// <summary>Ventilateurs forcés à 100 % jusqu'à l'heure indiquée (bouton Identifier).</summary>
    public static readonly ConcurrentDictionary<string, DateTime> Identify = new();

    static readonly Dictionary<string, double> _lastTemp = new();
    static double? _lastGpuSent;

    public static bool IsBoardFan(SensorInfo s) =>
        s.Type == SensorType.Control && s.HwType is HardwareType.SuperIO or HardwareType.EmbeddedController or HardwareType.Cooler;

    public static void Register(Sampler sampler)
    {
        sampler.Workers.Add(snap => Apply(sampler, snap));
        sampler.ShutdownActions.Add(() => RestoreAll(sampler));
    }

    static Dictionary<string, double> ComputeCurves(Snapshot s)
    {
        var curves = AppSettings.Current.Curves;
        var r = new Dictionary<string, double>();
        foreach (var c in curves.Where(c => c.Kind == CurveKind.Graph))
        {
            if (s.Sensors.FirstOrDefault(x => x.Id == c.SourceId)?.Value is not float t) continue;
            double eff = FanCurve.Hyst(t, _lastTemp.TryGetValue(c.Id, out var last) ? last : null, c.Hysteresis);
            _lastTemp[c.Id] = eff;
            r[c.Id] = c.Evaluate(eff);
        }
        foreach (var c in curves.Where(c => c.Kind == CurveKind.Mix))
        {
            var vals = c.MixOf.Where(r.ContainsKey).Select(id => r[id]).ToList();
            if (vals.Count > 0) r[c.Id] = vals.Max();
        }
        return r;
    }

    /// <summary>Consigne en %, ou null pour rendre la main au BIOS / pilote.</summary>
    static double? Target(FanConfig cfg, string id, Dictionary<string, double> curves)
    {
        if (Identify.TryGetValue(id, out var until) && until > DateTime.UtcNow) return 100;
        return cfg.Mode switch
        {
            FanMode.Fixed => cfg.FixedPercent,
            // Courbe absente ou sonde illisible : on rend la main plutôt que de figer la vitesse
            FanMode.Curve => cfg.CurveId != null && curves.TryGetValue(cfg.CurveId, out var v) ? v : null,
            _ => null,
        };
    }

    static void Apply(Sampler sampler, Snapshot snap)
    {
        var curves = ComputeCurves(snap);
        Values = curves;
        foreach (var (id, cfg) in AppSettings.Current.Fans.ToArray())
        {
            if (!sampler.SensorsById.TryGetValue(id, out var sensor) || sensor.Control is not { } ctl) continue;
            if (Target(cfg, id, curves) is not double v)
            {
                if (ctl.ControlMode != ControlMode.Default) ctl.SetDefault();
                continue;
            }
            v = Math.Clamp(Math.Round(v), ctl.MinSoftwareValue, ctl.MaxSoftwareValue);
            if (ctl.ControlMode != ControlMode.Software || Math.Abs(ctl.SoftwareValue - v) >= 1) ctl.SetSoftware((float)v);
        }

        if (Gpu is { } gpu)
        {
            double v = Target(AppSettings.Current.GpuFan, GpuId, curves) is double t ? Math.Max(Math.Round(t), gpu.FanMinLevel) : double.NaN;
            if (_lastGpuSent is double last && (double.IsNaN(last) && double.IsNaN(v) || Math.Abs(last - v) < 1)) return;
            gpu.SetFans(double.IsNaN(v) ? null : v);
            _lastGpuSent = v;
        }
    }

    static void RestoreAll(Sampler sampler)
    {
        foreach (var s in sampler.SensorsById.Values)
            if (s.Control is { ControlMode: not ControlMode.Default } c && s.Hardware.HardwareType is HardwareType.SuperIO or HardwareType.EmbeddedController or HardwareType.Cooler)
                c.SetDefault();
        Gpu?.SetFans(null); // ventilateurs GPU rendus au pilote à la fermeture
    }
}
