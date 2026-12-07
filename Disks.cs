using System.Runtime.InteropServices;
using DiskInfoToolkit;
using DiskInfoToolkit.Enums.Interop;

namespace Vigie;

enum Health { Inconnue, Bon, Prudence, Mauvais }

record SmartRow(string Id, string Name, string Current, string Worst, string Threshold, string Raw, Health State);

/// <summary>Copie figée des infos d'un disque (lue sur le thread d'échantillonnage, affichée sur le thread UI).</summary>
sealed class DiskDetail
{
    public int Number;
    public string Model = "", Firmware = "", Serial = "", Interface = "", TransferMode = "", Letters = "", Controller = "", Vendor = "";
    public bool IsNvme, IsSsd, Trim, WriteCache;
    public ulong Size, Free;
    public int? Temp, TempWarn, TempCrit, Life;
    public ulong? HostReadsGB, HostWritesGB;
    public ulong PowerOnCount, PowerOnHours;
    public Health Health;
    public List<SmartRow> Smart = new();

    // Attributs dont une valeur brute non nulle signale des secteurs abîmés (mêmes règles que CrystalDiskInfo)
    static readonly byte[] BadSectorIds = { 0x05, 0xC5, 0xC6 };

    public static DiskDetail From(Storage s)
    {
        var d = new DiskDetail
        {
            Number = s.DriveNumber, Model = s.Model?.Trim() ?? "", Firmware = s.Firmware?.Trim() ?? "", Serial = s.SerialNumber?.Trim() ?? "",
            Interface = s.BusType.ToString().Replace("BusType", ""), IsNvme = s.IsNVMe, IsSsd = s.IsSSD, Trim = s.IsTrimSupported,
            WriteCache = s.IsVolatileWriteCachePresent, Size = s.TotalSize, Free = s.TotalFreeSize ?? 0,
            Controller = s.StorageController ?? "", Vendor = s.Vendor ?? "",
            TransferMode = s.ATAInfo is { } ata ? ata.TransferMode.ToString().Replace("TransferMode", "") : s.IsNVMe ? "PCIe NVMe" : "",
            Letters = string.Join(" ", (s.Partitions ?? new()).Where(p => p.DriveLetter != null).Select(p => $"{p.DriveLetter}:")),
        };
        var sm = s.Smart;
        if (sm == null) return d;
        d.Temp = sm.Temperature; d.TempWarn = sm.TemperatureWarning; d.TempCrit = sm.TemperatureCritical; d.Life = sm.Life;
        d.HostReadsGB = sm.HostReads; d.HostWritesGB = sm.HostWrites; d.PowerOnCount = sm.PowerOnCount;
        d.PowerOnHours = sm.MeasuredPowerOnHours > 0 ? sm.MeasuredPowerOnHours : sm.DetectedPowerOnHours;

        var worst = Health.Bon;
        foreach (var a in sm.SmartAttributes ?? new())
        {
            var st = a.Attribute;
            ulong raw = RawLow(st.RawValue, d.IsNvme ? 8 : 4);
            var h = Health.Bon;
            if (!d.IsNvme && st.Threshold > 0 && st.CurrentValue > 0 && st.CurrentValue <= st.Threshold) h = Health.Mauvais;
            else if (!d.IsNvme && BadSectorIds.Contains(st.ID) && raw > 0) h = Health.Prudence;
            else if (d.IsNvme && a.Info?.Type.ToString() is "CriticalWarning" or "MediaAndDataIntegrityErrors" && raw > 0) h = Health.Prudence;
            if (h > worst) worst = h;
            d.Smart.Add(new SmartRow(
                (d.IsNvme && a.Info != null ? a.Info.ID : st.ID).ToString("X2"), Translate(a.Info?.Type.ToString(), a.Info?.Name),
                d.IsNvme ? "" : st.CurrentValue.ToString(), d.IsNvme ? "" : st.WorstValue.ToString(), d.IsNvme ? "" : st.Threshold.ToString(),
                d.IsNvme ? $"{raw:N0}" : RawHex(st.RawValue), h));
        }
        if (d.IsNvme && sm.Life is < 10) worst = (Health)Math.Max((int)worst, (int)Health.Prudence);
        // La bibliothèque donne son verdict pour la plupart des disques ; sinon, notre évaluation attribut par attribut
        d.Health = sm.DiskStatus switch
        {
            DiskStatus.Good => worst == Health.Bon ? Health.Bon : worst,
            DiskStatus.Caution => Health.Prudence,
            DiskStatus.Bad => Health.Mauvais,
            _ => d.Smart.Count > 0 ? worst : Health.Inconnue,
        };
        return d;
    }

    static ulong RawLow(byte[]? b, int n)
    {
        if (b == null) return 0;
        ulong v = 0;
        for (int i = Math.Min(n, b.Length) - 1; i >= 0; i--) v = (v << 8) | b[i];
        return v;
    }

    /// <summary>Valeur brute sur 6 octets en hexadécimal, octet de poids fort à gauche (format CrystalDiskInfo).</summary>
    static string RawHex(byte[]? b) => b == null ? "" : string.Concat(b.Take(6).Reverse().Select(x => x.ToString("X2")));

    static readonly Dictionary<string, string> Fr = new()
    {
        ["ReadErrorRate"] = "Taux d'erreurs de lecture", ["SpinUpTime"] = "Temps de démarrage", ["StartStopCount"] = "Nombre de démarrages/arrêts",
        ["ReallocatedSectorsCount"] = "Secteurs réalloués", ["SeekErrorRate"] = "Taux d'erreurs de positionnement", ["PowerOnHours"] = "Heures de fonctionnement",
        ["SpinRetryCount"] = "Tentatives de rotation", ["PowerCycleCount"] = "Nombre d'allumages", ["EndToEndError"] = "Erreurs bout en bout",
        ["UncorrectableErrors"] = "Erreurs non corrigibles signalées", ["CommandTimeout"] = "Expirations de commandes", ["HighFlyWrites"] = "Écritures en vol haut",
        ["AirflowTemperature"] = "Température du flux d'air", ["GSenseErrorRate"] = "Erreurs de chocs (G-Sense)", ["PowerOffRetractCount"] = "Rétractions à la coupure",
        ["LoadUnloadCycleCount"] = "Cycles chargement/déchargement", ["Temperature"] = "Température", ["PendingSectorCount"] = "Secteurs en attente",
        ["UncorrectableSectorCount"] = "Secteurs non corrigibles", ["CRCErrorCount"] = "Erreurs CRC UltraDMA", ["HeadFlyingHours"] = "Heures de vol des têtes",
        ["HostDataWritten"] = "Données écrites (hôte)", ["HostDataRead"] = "Données lues (hôte)", ["FreeFallProtection"] = "Protection anti-chute",
        ["CriticalWarning"] = "Avertissement critique", ["CompositeTemperature"] = "Température composite", ["AvailableSpare"] = "Réserve disponible (%)",
        ["AvailableSpareThreshold"] = "Seuil de réserve (%)", ["PercentageUsed"] = "Usure (%)", ["HostReadCommands"] = "Commandes de lecture",
        ["HostWriteCommands"] = "Commandes d'écriture", ["ControllerBusyTime"] = "Temps d'occupation du contrôleur (min)", ["UnsafeShutdownCount"] = "Arrêts non sécurisés",
        ["MediaAndDataIntegrityErrors"] = "Erreurs d'intégrité des données", ["NumberOfErrorInformationLogEntries"] = "Entrées du journal d'erreurs",
        ["WarningCompositeTemperatureTime"] = "Temps en température d'alerte (min)", ["CriticalCompositeTemperatureTime"] = "Temps en température critique (min)",
        ["WearLevelingCount"] = "Nivellement d'usure", ["TotalEraseCount"] = "Nombre total d'effacements", ["RemainingLife"] = "Durée de vie restante",
        ["UnexpectedPowerLoss"] = "Coupures inattendues", ["ProgramFailCount"] = "Échecs de programmation", ["EraseFailCount"] = "Échecs d'effacement",
    };

    static string Translate(string? type, string? english)
    {
        if (type != null && Fr.TryGetValue(type, out var f)) return f;
        if (type?.StartsWith("TemperatureSensor") == true) return $"Capteur de température {type[^1]}";
        return english ?? "?";
    }
}

/// <summary>Activité d'un disque physique (compteurs PDH « PhysicalDisk(n X:) »).</summary>
record DiskActivity(int Number, string Letters, double Active, double Read, double Write);

/// <summary>Compteurs PDH à joker (*) : une valeur par instance (un disque physique, etc.).</summary>
sealed class PdhArray
{
    readonly IntPtr _query;
    readonly IntPtr[] _counters;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

    public PdhArray(params string[] paths)
    {
        Native.PdhOpenQuery(null, IntPtr.Zero, out _query);
        _counters = paths.Select(p => { Native.PdhAddEnglishCounter(_query, p, IntPtr.Zero, out var c); return c; }).ToArray();
        Native.PdhCollectQueryData(_query);
    }

    public Dictionary<string, double>[] Read()
    {
        Native.PdhCollectQueryData(_query);
        return _counters.Select(ReadOne).ToArray();
    }

    static Dictionary<string, double> ReadOne(IntPtr counter)
    {
        var r = new Dictionary<string, double>();
        uint size = 0;
        PdhGetFormattedCounterArray(counter, Native.PDH_FMT_DOUBLE_NOCAP100, ref size, out _, IntPtr.Zero);
        if (size == 0) return r;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, Native.PDH_FMT_DOUBLE_NOCAP100, ref size, out uint n, buf) != 0) return r;
            for (int i = 0; i < n; i++)
            {
                IntPtr item = buf + i * 24; // x64 : pointeur de nom (8) + PDH_FMT_COUNTERVALUE (16)
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                r[name] = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return r;
    }
}
