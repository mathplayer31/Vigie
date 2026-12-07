using NvAPIWrapper;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.GPU;
using NvAPIWrapper.Native.GPU.Structures;

namespace Vigie;

/// <summary>
/// Overclocking NVIDIA via les fonctions NVAPI non documentées (mêmes appels que les outils d'OC du marché).
/// Toutes les méthodes s'exécutent sur le thread d'échantillonnage (via Sampler.Post).
/// </summary>
sealed class GpuOc
{
    // Limites de sécurité de Vigie, plus strictes que celles du pilote (±1000 MHz)
    public const int CoreMin = -200, CoreMax = 200, MemMin = -500, MemMax = 1000;

    readonly PhysicalGPU _gpu;
    public string Name { get; }
    public double PowerMinPct { get; }
    public double PowerMaxPct { get; }
    public double PowerDefaultPct { get; }
    public uint FanMinLevel { get; private set; } = 30;
    readonly uint[] _fanIds;

    GpuOc(PhysicalGPU gpu)
    {
        _gpu = gpu;
        Name = gpu.FullName;
        var p = GPUApi.ClientPowerPoliciesGetInfo(gpu.Handle).PowerPolicyInfoEntries[0];
        (PowerMinPct, PowerDefaultPct, PowerMaxPct) = (p.MinimumPowerInPCM / 1000.0, p.DefaultPowerInPCM / 1000.0, p.MaximumPowerInPCM / 1000.0);
        var fans = GPUApi.GetClientFanCoolersStatus(gpu.Handle).FanCoolersStatusEntries;
        _fanIds = fans.Select(f => f.CoolerId).ToArray();
        if (fans.Length > 0) FanMinLevel = fans.Max(f => f.CurrentMinimumLevel);
    }

    /// <summary>Premier GPU NVIDIA, ou null si absent ou si NVAPI refuse les fonctions d'OC.</summary>
    public static GpuOc? TryOpen(out string? error)
    {
        error = null;
        try
        {
            NVIDIA.Initialize();
            var gpu = PhysicalGPU.GetPhysicalGPUs().FirstOrDefault();
            if (gpu == null) { error = "Aucun GPU NVIDIA détecté."; return null; }
            return new GpuOc(gpu);
        }
        catch (Exception e) { error = $"NVAPI indisponible : {e.Message}"; return null; }
    }

    public static int ClampCore(int mhz) => Math.Clamp(mhz, CoreMin, CoreMax);
    public static int ClampMem(int mhz) => Math.Clamp(mhz, MemMin, MemMax);
    public double ClampPower(double pct) => Math.Clamp(pct, PowerMinPct, PowerMaxPct);

    public (int Core, int Mem, double Power) Read()
    {
        int core = 0, mem = 0;
        var ps = GPUApi.GetPerformanceStates20(_gpu.Handle);
        foreach (var c in ps.Clocks.Values.SelectMany(x => x))
        {
            if (!c.IsEditable) continue;
            if (c.DomainId == PublicClockDomain.Graphics) core = c.FrequencyDeltaInkHz.DeltaValue / 1000;
            if (c.DomainId == PublicClockDomain.Memory) mem = c.FrequencyDeltaInkHz.DeltaValue / 1000;
        }
        double power = GPUApi.ClientPowerPoliciesGetStatus(_gpu.Handle).PowerPolicyStatusEntries[0].PowerTargetInPCM / 1000.0;
        return (core, mem, power);
    }

    /// <summary>Applique décalages et power limit, toujours bornés ; valeurs hors limites ramenées aux bornes.</summary>
    public void Apply(int coreMHz, int memMHz, double powerPct)
    {
        coreMHz = ClampCore(coreMHz);
        memMHz = ClampMem(memMHz);
        powerPct = ClampPower(powerPct);
        var state = new PerformanceStates20InfoV1.PerformanceState20(
            PerformanceStateId.P0_3DPerformance,
            new[]
            {
                new PerformanceStates20ClockEntryV1(PublicClockDomain.Graphics, new PerformanceStates20ParameterDelta(coreMHz * 1000)),
                new PerformanceStates20ClockEntryV1(PublicClockDomain.Memory, new PerformanceStates20ParameterDelta(memMHz * 1000)),
            },
            Array.Empty<PerformanceStates20BaseVoltageEntryV1>());
        GPUApi.SetPerformanceStates20(_gpu.Handle, new PerformanceStates20InfoV1(new[] { state }, 2, 0));
        GPUApi.ClientPowerPoliciesSetStatus(_gpu.Handle, new PrivatePowerPoliciesStatusV1(new[]
        {
            new PrivatePowerPoliciesStatusV1.PowerPolicyStatusEntry((uint)Math.Round(powerPct * 1000)),
        }));
    }

    /// <summary>null = mode automatique du pilote ; sinon pourcentage, jamais sous le minimum matériel.</summary>
    public void SetFans(double? percent)
    {
        var entries = _fanIds.Select(id => percent is double p
            ? new PrivateFanCoolersControlV1.FanCoolersControlEntry(id, FanCoolersControlMode.Manual, (uint)Math.Clamp(Math.Round(p), FanMinLevel, 100))
            : new PrivateFanCoolersControlV1.FanCoolersControlEntry(id, FanCoolersControlMode.Auto)).ToArray();
        GPUApi.SetClientFanCoolersControl(_gpu.Handle, new PrivateFanCoolersControlV1(entries, 0));
    }

    public (uint Level, uint Rpm, bool Manual)[] ReadFans()
    {
        var st = GPUApi.GetClientFanCoolersStatus(_gpu.Handle).FanCoolersStatusEntries;
        var ctl = GPUApi.GetClientFanCoolersControl(_gpu.Handle).FanCoolersControlEntries;
        return st.Select(s => (s.CurrentLevel, s.CurrentRPM, ctl.Any(c => c.CoolerId == s.CoolerId && c.ControlMode == FanCoolersControlMode.Manual))).ToArray();
    }

    public void Reset()
    {
        Apply(0, 0, PowerDefaultPct);
        SetFans(null);
    }
}
