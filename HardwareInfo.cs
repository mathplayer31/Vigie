using System.Management;

namespace Vigie;

/// <summary>Informations fixes du matériel (WMI), lues une fois au démarrage hors du thread UI.</summary>
sealed class HardwareInfo
{
    public int CpuBaseMHz;
    public int Sockets;
    public int CpuCores;
    public long L1KB, L2KB, L3KB;
    public int RamSpeedMTs;
    public string RamType = "";
    public string RamFormFactor = "";
    public int RamSlotsUsed, RamSlotsTotal;
    public List<string> RamModules = new();
    public string GpuDriver = "";

    public static readonly Task<HardwareInfo> Current = Task.Run(Load);

    static IEnumerable<ManagementBaseObject> Query(string wql)
    {
        try { using var s = new ManagementObjectSearcher(wql); return s.Get().Cast<ManagementBaseObject>().ToList(); }
        catch (ManagementException) { return Array.Empty<ManagementBaseObject>(); }
    }

    static long L(object? v) => v == null ? 0 : Convert.ToInt64(v);

    static HardwareInfo Load()
    {
        var h = new HardwareInfo();
        foreach (var p in Query("SELECT MaxClockSpeed, L2CacheSize, L3CacheSize, NumberOfCores FROM Win32_Processor"))
        {
            h.Sockets++;
            h.CpuBaseMHz = (int)L(p["MaxClockSpeed"]);
            h.CpuCores += (int)L(p["NumberOfCores"]);
            h.L2KB += L(p["L2CacheSize"]);
            h.L3KB += L(p["L3CacheSize"]);
        }
        foreach (var c in Query("SELECT Purpose, InstalledSize FROM Win32_CacheMemory"))
            if ((c["Purpose"] as string ?? "").Contains("L1")) h.L1KB += L(c["InstalledSize"]);

        foreach (var m in Query("SELECT Manufacturer, PartNumber, Capacity, ConfiguredClockSpeed, Speed, FormFactor, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
        {
            h.RamSlotsUsed++;
            h.RamSpeedMTs = (int)Math.Max(h.RamSpeedMTs, L(m["ConfiguredClockSpeed"]) is > 0 and var c ? c : L(m["Speed"]));
            h.RamType = L(m["SMBIOSMemoryType"]) switch { 26 => "DDR4", 34 => "DDR5", 24 => "DDR3", _ => h.RamType };
            h.RamFormFactor = L(m["FormFactor"]) switch { 8 => "DIMM", 12 => "SODIMM", _ => h.RamFormFactor };
            h.RamModules.Add($"{(m["Manufacturer"] as string)?.Trim()} {(m["PartNumber"] as string)?.Trim()} : {Fmt.Bytes(L(m["Capacity"]))}");
        }
        foreach (var a in Query("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray")) h.RamSlotsTotal += (int)L(a["MemoryDevices"]);

        foreach (var v in Query("SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController"))
        {
            if ((v["Name"] as string ?? "").Contains("Parsec")) continue;
            var ver = v["DriverVersion"] as string ?? "";
            // Pilote NVIDIA : 32.0.16.2124 correspond à la version commerciale 621.24
            var digits = new string(ver.Split('.').Skip(2).SelectMany(x => x).ToArray());
            h.GpuDriver = (v["Name"] as string ?? "").Contains("NVIDIA") && digits.Length >= 5
                ? $"{digits[^5..^2]}.{digits[^2..]} ({ver})"
                : ver;
            if (v["DriverDate"] is string d && d.Length >= 8) h.GpuDriver += $", du {d[6..8]}/{d[4..6]}/{d[..4]}";
        }
        return h;
    }
}
