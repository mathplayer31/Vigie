using NvAPIWrapper;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.GPU;
using NvAPIWrapper.Native.GPU.Structures;

namespace Vigie;

/// <summary>Plage d'un réglage, telle qu'annoncée par le pilote, avec un repère prudent.</summary>
readonly record struct OcRange(int Min, int Max, int Recommended)
{
    public int Clamp(int v) => Math.Clamp(v, Min, Max);
}

/// <summary>Overclocking d'une carte graphique. Décalages en MHz par rapport à l'usine ; tout s'exécute sur le thread d'échantillonnage.</summary>
interface IGpuOc
{
    string Name { get; }
    OcRange Core { get; }
    OcRange Mem { get; }
    /// <summary>Limite de puissance en % de la valeur d'usine (100 = défaut).</summary>
    OcRange Power { get; }
    int PowerDefault { get; }
    uint FanMinLevel { get; }
    (int Core, int Mem, int Power) Read();
    /// <summary>Applique les valeurs, ramenées aux bornes du pilote.</summary>
    void Apply(int coreMHz, int memMHz, int powerPct);
    /// <summary>null = mode automatique du pilote ; sinon pourcentage, jamais sous le minimum matériel.</summary>
    void SetFans(double? percent);
    void Reset();
}

static class GpuOc
{
    /// <summary>Première carte NVIDIA, sinon première carte AMD ; null avec la raison si aucune n'est pilotable.</summary>
    public static IGpuOc? Open(out string? error)
    {
        var nv = NvidiaOc.TryOpen(out var nvError);
        if (nv != null) { error = null; return nv; }
        var amd = AmdOc.TryOpen(out var amdError);
        error = amd == null ? $"{nvError} {amdError}" : null;
        return amd;
    }
}

/// <summary>NVIDIA via les fonctions NVAPI non documentées (mêmes appels que les outils d'OC du marché).</summary>
sealed class NvidiaOc : IGpuOc
{
    readonly PhysicalGPU _gpu;
    readonly uint[] _fanIds;
    public string Name { get; }
    public OcRange Core { get; }
    public OcRange Mem { get; }
    public OcRange Power { get; }
    public int PowerDefault { get; }
    public uint FanMinLevel { get; } = 30;

    NvidiaOc(PhysicalGPU gpu)
    {
        _gpu = gpu;
        Name = gpu.FullName;
        var p = GPUApi.ClientPowerPoliciesGetInfo(gpu.Handle).PowerPolicyInfoEntries[0];
        PowerDefault = (int)Math.Round(p.DefaultPowerInPCM / 1000.0);
        int pmax = (int)(p.MaximumPowerInPCM / 1000);
        Power = new((int)Math.Ceiling(p.MinimumPowerInPCM / 1000.0), pmax, pmax); // monter la limite de puissance est sans risque : repère au maximum
        var clocks = GPUApi.GetPerformanceStates20(gpu.Handle).Clocks.Values.SelectMany(x => x).Where(c => c.IsEditable).ToList();
        Core = RangeOf(clocks, PublicClockDomain.Graphics, 100);
        Mem = RangeOf(clocks, PublicClockDomain.Memory, 500);
        var fans = GPUApi.GetClientFanCoolersStatus(gpu.Handle).FanCoolersStatusEntries;
        _fanIds = fans.Select(f => f.CoolerId).ToArray();
        if (fans.Length > 0) FanMinLevel = fans.Max(f => f.CurrentMinimumLevel);
    }

    static OcRange RangeOf(List<NvAPIWrapper.Native.Interfaces.GPU.IPerformanceStates20ClockEntry> clocks, PublicClockDomain domain, int recommended)
    {
        var c = clocks.FirstOrDefault(x => x.DomainId == domain);
        if (c == null) return new(0, 0, 0);
        var r = c.FrequencyDeltaInkHz.DeltaRange;
        int min = r.Minimum / 1000, max = r.Maximum / 1000;
        return new(min, max, Math.Clamp(recommended, min, max));
    }

    public static NvidiaOc? TryOpen(out string? error)
    {
        error = null;
        try
        {
            NVIDIA.Initialize();
            var gpu = PhysicalGPU.GetPhysicalGPUs().FirstOrDefault();
            if (gpu == null) { error = "Aucun GPU NVIDIA détecté."; return null; }
            return new NvidiaOc(gpu);
        }
        catch (Exception e) { error = $"NVAPI indisponible : {e.Message}."; return null; }
    }

    public (int Core, int Mem, int Power) Read()
    {
        int core = 0, mem = 0;
        foreach (var c in GPUApi.GetPerformanceStates20(_gpu.Handle).Clocks.Values.SelectMany(x => x))
        {
            if (!c.IsEditable) continue;
            if (c.DomainId == PublicClockDomain.Graphics) core = c.FrequencyDeltaInkHz.DeltaValue / 1000;
            if (c.DomainId == PublicClockDomain.Memory) mem = c.FrequencyDeltaInkHz.DeltaValue / 1000;
        }
        int power = (int)Math.Round(GPUApi.ClientPowerPoliciesGetStatus(_gpu.Handle).PowerPolicyStatusEntries[0].PowerTargetInPCM / 1000.0);
        return (core, mem, power);
    }

    public void Apply(int coreMHz, int memMHz, int powerPct)
    {
        coreMHz = Core.Clamp(coreMHz);
        memMHz = Mem.Clamp(memMHz);
        powerPct = Power.Clamp(powerPct);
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
            new PrivatePowerPoliciesStatusV1.PowerPolicyStatusEntry((uint)(powerPct * 1000)),
        }));
    }

    public void SetFans(double? percent)
    {
        var entries = _fanIds.Select(id => percent is double p
            ? new PrivateFanCoolersControlV1.FanCoolersControlEntry(id, FanCoolersControlMode.Manual, (uint)Math.Clamp(Math.Round(p), FanMinLevel, 100))
            : new PrivateFanCoolersControlV1.FanCoolersControlEntry(id, FanCoolersControlMode.Auto)).ToArray();
        GPUApi.SetClientFanCoolersControl(_gpu.Handle, new PrivateFanCoolersControlV1(entries, 0));
    }

    public void Reset()
    {
        Apply(0, 0, PowerDefault);
        SetFans(null);
    }
}
