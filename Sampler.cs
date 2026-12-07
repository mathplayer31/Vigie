using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using LibreHardwareMonitor.Hardware;

namespace Vigie;

sealed class Snapshot
{
    public List<ProcInfo> Procs = new();
    public double CpuTotal;
    public double[] Cores = Array.Empty<double>();
    public ulong MemTotal, MemUsed, CommitTotal, CommitLimit, MemCached, PagedPool, NonPagedPool;
    /// <summary>Fréquence relative à la fréquence de base, en % (comme la « Vitesse » du Gestionnaire des tâches).</summary>
    public double CpuPerfPct;
    public uint ProcessCount, ThreadCount, HandleCount;
    public double DiskActive, DiskRead, DiskWrite;
    public double NetDown, NetUp;
    public List<SensorInfo> Sensors = new();
    public List<DiskActivity> Disks = new();
    /// <summary>Infos SMART complètes (admin uniquement).</summary>
    public List<DiskDetail> Storage = new();

    public float? Find(HardwareType hw, SensorType type, string name) =>
        Sensors.FirstOrDefault(s => s.HwType == hw && s.Type == type && s.Name == name)?.Value;
}

record SensorInfo(string Id, string Hardware, HardwareType HwType, string Name, SensorType Type, float? Value, float? Min, float? Max);

/// <summary>Une seule boucle d'échantillonnage à 1 s sur un thread de fond ; l'UI reçoit un instantané figé.</summary>
sealed class Sampler : IDisposable
{
    public static readonly bool IsAdmin = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
        .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

    public static readonly string CpuName = (Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string)?.Trim() ?? "Processeur";

    public event Action<Snapshot>? Updated;
    /// <summary>Exécutés sur le thread de fond après chaque échantillon (courbes de ventilateurs).</summary>
    public readonly List<Action<Snapshot>> Workers = new();
    /// <summary>Exécutées sur le thread de fond à la fermeture, avant de libérer le matériel (retour au mode BIOS/pilote).</summary>
    public readonly List<Action> ShutdownActions = new();

    public readonly ProcessReader Processes = new();
    public readonly int[] CoreEfficiency = ReadEfficiencyClasses();
    public Snapshot Last = new();

    readonly ConcurrentQueue<Action> _commands = new();
    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    readonly CancellationTokenSource _cts = new();
    readonly Pdh _pdh;
    readonly PdhArray _diskPdh = new(@"\PhysicalDisk(*)\% Idle Time", @"\PhysicalDisk(*)\Disk Read Bytes/sec", @"\PhysicalDisk(*)\Disk Write Bytes/sec");
    readonly Thread _thread;
    long _netRx, _netTx;
    bool _hardwareTried;

    /// <summary>LibreHardwareMonitor ; à n'utiliser que depuis le thread d'échantillonnage (via Post ou Workers).</summary>
    public Computer? Hardware { get; private set; }
    /// <summary>Capteurs par identifiant, même règle de thread que Hardware.</summary>
    public readonly Dictionary<string, ISensor> SensorsById = new();

    public Sampler()
    {
        int n = Environment.ProcessorCount;
        var paths = new List<string> { @"\Processor Information(_Total)\% Processor Utility" };
        for (int i = 0; i < n; i++) paths.Add($@"\Processor Information(0,{i})\% Processor Utility");
        paths.Add(@"\PhysicalDisk(_Total)\% Idle Time");
        paths.Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        paths.Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        paths.Add(@"\Processor Information(_Total)\% Processor Performance");
        _pdh = new Pdh(paths);
        (_netRx, _netTx) = ReadNetTotals();
        _thread = new Thread(Loop) { IsBackground = true, Name = "Échantillonnage" };
        _thread.Start();
    }

    /// <summary>Exécute une action sur le thread d'échantillonnage (accès matériel sérialisé).</summary>
    public void Post(Action a) => _commands.Enqueue(a);

    void Loop()
    {
        var next = DateTime.UtcNow;
        while (!_cts.IsCancellationRequested)
        {
            while (_commands.TryDequeue(out var cmd)) Safe(cmd);
            var snap = Sample();
            foreach (var w in Workers) Safe(() => w(snap));
            Last = snap;
            _ui.InvokeAsync(() => Updated?.Invoke(snap), DispatcherPriority.Background);
            if (Hardware == null && !_hardwareTried) { _hardwareTried = true; Safe(OpenHardware); } // après le 1er échantillon : la liste des processus s'affiche sans attendre
            next += TimeSpan.FromSeconds(1);
            var wait = next - DateTime.UtcNow;
            if (wait < TimeSpan.Zero) next = DateTime.UtcNow; else _cts.Token.WaitHandle.WaitOne(wait);
        }
        while (_commands.TryDequeue(out var cmd)) Safe(cmd);
        foreach (var a in ShutdownActions) Safe(a);
        Safe(() => Hardware?.Close());
    }

    void OpenHardware()
    {
        var c = new Computer
        {
            // Pas de IsMemoryEnabled : le scan SPD des barrettes via SMBus prend ~8 s et la RAM utilisée est déjà lue ailleurs
            IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true,
            IsControllerEnabled = true, IsStorageEnabled = true,
        };
        c.Open();
        Hardware = c;
    }

    void ReadSensors(Snapshot s)
    {
        if (Hardware == null) return;
        foreach (var hw in Hardware.Hardware) Add(hw);

        void Add(IHardware hw)
        {
            hw.Update();
            if (hw is LibreHardwareMonitor.Hardware.Storage.StorageDevice sd) Safe(() => s.Storage.Add(DiskDetail.From(sd.Storage)));
            foreach (var sub in hw.SubHardware) Add(sub);
            foreach (var se in hw.Sensors)
            {
                var id = se.Identifier.ToString();
                SensorsById[id] = se;
                s.Sensors.Add(new SensorInfo(id, hw.Name, hw.HardwareType, se.Name, se.SensorType, se.Value, se.Min, se.Max));
            }
        }
    }

    static void Safe(Action a)
    {
        try { a(); } catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
    }

    Snapshot Sample()
    {
        var s = new Snapshot { Procs = Processes.Read() };
        var v = _pdh.Read();
        int n = Environment.ProcessorCount;
        s.CpuTotal = Math.Min(100, v[0]);
        s.Cores = new double[n];
        for (int i = 0; i < n; i++) s.Cores[i] = Math.Min(100, v[1 + i]);
        s.DiskActive = Math.Clamp(100 - v[n + 1], 0, 100);
        s.DiskRead = v[n + 2];
        s.DiskWrite = v[n + 3];
        s.CpuPerfPct = v[n + 4];
        var dk = _diskPdh.Read();
        foreach (var (inst, idle) in dk[0])
        {
            // Instance « 2 F: » : numéro du disque physique puis ses lettres
            var parts = inst.Split(' ', 2);
            if (!int.TryParse(parts[0], out int num)) continue;
            s.Disks.Add(new DiskActivity(num, parts.Length > 1 ? parts[1] : "", Math.Clamp(100 - idle, 0, 100), dk[1].GetValueOrDefault(inst), dk[2].GetValueOrDefault(inst)));
        }
        s.Disks.Sort((a, b) => string.CompareOrdinal(a.Letters == "" ? "~" : a.Letters, b.Letters == "" ? "~" : b.Letters));

        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        Native.GlobalMemoryStatusEx(ref m);
        s.MemTotal = m.ullTotalPhys;
        s.MemUsed = m.ullTotalPhys - m.ullAvailPhys;
        s.CommitLimit = m.ullTotalPageFile;
        s.CommitTotal = m.ullTotalPageFile - m.ullAvailPageFile;
        var pi = new Native.PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<Native.PERFORMANCE_INFORMATION>() };
        if (Native.GetPerformanceInfo(ref pi, pi.cb))
        {
            ulong page = (ulong)pi.PageSize;
            (s.MemCached, s.PagedPool, s.NonPagedPool) = ((ulong)pi.SystemCache * page, (ulong)pi.KernelPaged * page, (ulong)pi.KernelNonpaged * page);
            (s.ProcessCount, s.ThreadCount, s.HandleCount) = (pi.ProcessCount, pi.ThreadCount, pi.HandleCount);
        }

        var (rx, tx) = ReadNetTotals();
        s.NetDown = Math.Max(0, rx - _netRx);
        s.NetUp = Math.Max(0, tx - _netTx);
        (_netRx, _netTx) = (rx, tx);
        Safe(() => ReadSensors(s));
        return s;
    }

    static (long, long) ReadNetTotals()
    {
        long rx = 0, tx = 0;
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var st = ni.GetIPStatistics();
            rx += st.BytesReceived;
            tx += st.BytesSent;
        }
        return (rx, tx);
    }

    /// <summary>Classe d'efficacité par cœur logique (plus haut = P-core sur Intel hybride).</summary>
    static int[] ReadEfficiencyClasses()
    {
        var r = new int[Environment.ProcessorCount];
        Native.GetSystemCpuSetInformation(IntPtr.Zero, 0, out int len, IntPtr.Zero, 0);
        if (len <= 0) return r;
        IntPtr buf = Marshal.AllocHGlobal(len);
        try
        {
            if (!Native.GetSystemCpuSetInformation(buf, len, out len, IntPtr.Zero, 0)) return r;
            for (int off = 0; off < len;)
            {
                int size = Marshal.ReadInt32(buf, off);
                if (size <= 0) break;
                int lp = Marshal.ReadByte(buf, off + 14);
                if (Marshal.ReadInt16(buf, off + 12) == 0 && lp < r.Length) r[lp] = Marshal.ReadByte(buf, off + 18);
                off += size;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return r;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _thread.Join(5000);
        Processes.Dispose();
    }
}
