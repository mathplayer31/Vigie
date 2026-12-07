using System.Runtime.InteropServices;

namespace Vigie;

/// <summary>
/// AMD Radeon RX 5000 et plus récentes via ADL Overdrive8 (atiadlxx.dll, livrée avec le pilote Adrenalin).
/// Overdrive8 travaille en valeurs absolues (MHz max, % de puissance en écart) : on les convertit en décalages comme pour NVIDIA.
/// shortcut: écrit d'après le SDK ADL, jamais testé sur une vraie carte AMD ; vérifier sur matériel avant d'y toucher.
/// </summary>
sealed class AmdOc : IGpuOc
{
    // Identifiants de ADLOD8SettingId (adl_defines.h)
    const int GfxMax = 0, MemMax = 8, PowerPct = 9, FanMinSpeed = 10, ZeroRpm = 15, FanCurveFirst = 19, FanCurveLast = 28;

    readonly IntPtr _ctx;
    readonly int _adapter;
    readonly Dictionary<int, (int Min, int Max, int Default)> _init;
    readonly int _count;
    readonly int _gfxDefault, _memDefault;

    public string Name { get; }
    public OcRange Core { get; }
    public OcRange Mem { get; }
    public OcRange Power { get; }
    public int PowerDefault => 100;
    public uint FanMinLevel { get; }

    AmdOc(IntPtr ctx, int adapter, string name, Dictionary<int, (int, int, int)> init, int count)
    {
        (_ctx, _adapter, Name, _init, _count) = (ctx, adapter, name, init, count);
        var g = Get(GfxMax); var m = Get(MemMax); var p = Get(PowerPct);
        (_gfxDefault, _memDefault) = (g.Default, m.Default);
        Core = Offsets(g, 2);
        Mem = Offsets(m, 2);
        Power = new(100 + p.Min, 100 + p.Max, 100 + p.Max);
        FanMinLevel = (uint)Math.Max(0, Get(FanMinSpeed).Min);
    }

    (int Min, int Max, int Default) Get(int id) => _init.TryGetValue(id, out var v) ? v : (0, 0, 0);

    /// <summary>Plage en décalage par rapport à l'usine ; repère prudent à +pct % de la fréquence d'usine.</summary>
    static OcRange Offsets((int Min, int Max, int Default) s, int pct)
    {
        int min = s.Min - s.Default, max = s.Max - s.Default;
        return new(min, max, Math.Clamp(s.Default * pct / 100, min, max));
    }

    public static AmdOc? TryOpen(out string? error)
    {
        error = null;
        try
        {
            if (Adl2_Main_Control_Create(Malloc, 1, out var ctx) != 0) { error = "Pilote AMD (ADL) introuvable."; return null; }
            if (Adl2_Adapter_NumberOfAdapters_Get(ctx, out int n) != 0 || n <= 0) { error = "Aucun GPU AMD détecté."; return null; }
            int size = Marshal.SizeOf<AdapterInfo>();
            var buf = Marshal.AllocHGlobal(size * n);
            try
            {
                if (Adl2_Adapter_AdapterInfo_Get(ctx, buf, size * n) != 0) { error = "ADL : lecture des cartes impossible."; return null; }
                for (int i = 0; i < n; i++)
                {
                    var a = Marshal.PtrToStructure<AdapterInfo>(buf + i * size);
                    if (a.iVendorID != 0x1002) continue;
                    if (Adl2_Adapter_Active_Get(ctx, a.iAdapterIndex, out int active) != 0 || active == 0) continue;
                    if (Adl2_Overdrive_Caps(ctx, a.iAdapterIndex, out int supported, out _, out int version) != 0 || supported == 0 || version != 8) continue;
                    var init = ReadInit(ctx, a.iAdapterIndex, out int count);
                    if (init == null) continue;
                    return new AmdOc(ctx, a.iAdapterIndex, a.strAdapterName.Trim(), init, count);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            error = "Aucun GPU AMD compatible Overdrive8 (Radeon RX 5000 ou plus récente).";
            return null;
        }
        catch (DllNotFoundException) { error = "Pilote AMD (ADL) introuvable."; return null; }
        catch (EntryPointNotFoundException) { error = "Pilote AMD trop ancien pour Overdrive8."; return null; }
    }

    static Dictionary<int, (int, int, int)>? ReadInit(IntPtr ctx, int adapter, out int count)
    {
        count = 0;
        if (Adl2_Overdrive8_Init_SettingX2_Get(ctx, adapter, out _, out count, out var list) != 0 || list == IntPtr.Zero) return null;
        try
        {
            var d = new Dictionary<int, (int, int, int)>();
            for (int i = 0; i < count; i++)
            {
                var s = Marshal.PtrToStructure<SingleInit>(list + i * Marshal.SizeOf<SingleInit>());
                if (s.max > s.min) d[s.featureID] = (s.min, s.max, s.def);
            }
            return d;
        }
        finally { Marshal.FreeCoTaskMem(list); }
    }

    int[] Current()
    {
        if (Adl2_Overdrive8_Current_SettingX2_Get(_ctx, _adapter, out int n, out var list) != 0) throw new InvalidOperationException("ADL : lecture des réglages impossible.");
        try { var v = new int[n]; Marshal.Copy(list, v, 0, n); return v; }
        finally { Marshal.FreeCoTaskMem(list); }
    }

    public (int Core, int Mem, int Power) Read()
    {
        var c = Current();
        int At(int id) => id < c.Length ? c[id] : 0;
        return (At(GfxMax) - _gfxDefault, At(MemMax) - _memDefault, 100 + At(PowerPct));
    }

    public void Apply(int coreMHz, int memMHz, int powerPct) => Set(new()
    {
        [GfxMax] = (_gfxDefault + Core.Clamp(coreMHz), false),
        [MemMax] = (_memDefault + Mem.Clamp(memMHz), false),
        [PowerPct] = (Power.Clamp(powerPct) - 100, false),
    });

    /// <summary>Vitesse fixe = courbe plate sur les 5 points, arrêt à 0 tr/min désactivé ; null = courbe et réglages d'usine.</summary>
    public void SetFans(double? percent)
    {
        var w = new Dictionary<int, (int, bool)>();
        for (int id = FanCurveFirst; id <= FanCurveLast; id++)
        {
            if (!_init.ContainsKey(id)) continue;
            bool isSpeed = (id - FanCurveFirst) % 2 == 1; // température puis vitesse, 5 fois
            if (percent is double p) { if (isSpeed) w[id] = (Math.Clamp((int)Math.Round(p), Get(id).Min, Get(id).Max), false); }
            else w[id] = (0, true);
        }
        if (_init.ContainsKey(ZeroRpm)) w[ZeroRpm] = percent is null ? (0, true) : (0, false);
        if (w.Count > 0) Set(w);
    }

    public void Reset()
    {
        Set(new() { [GfxMax] = (0, true), [MemMax] = (0, true), [PowerPct] = (0, true) });
        SetFans(null);
    }

    /// <summary>Envoie les réglages demandés ; les autres gardent leur valeur actuelle.</summary>
    void Set(Dictionary<int, (int Value, bool Reset)> changes)
    {
        var cur = Current();
        int n = Math.Max(_count, cur.Length);
        const int Pad = 256; // le pilote lit un tableau de taille OD8_COUNT, qui varie selon la version du SDK : marge à zéro
        int[] set = new int[1 + 3 * (n + Pad)];
        set[0] = n;
        for (int id = 0; id < n; id++)
        {
            int v = id < cur.Length ? cur[id] : 0;
            bool req = changes.TryGetValue(id, out var ch);
            set[1 + 3 * id] = req ? ch.Value : v;
            set[2 + 3 * id] = req ? 1 : 0;
            set[3 + 3 * id] = req && ch.Reset ? 1 : 0;
        }
        var outBuf = new int[1 + n + Pad];
        int r = Adl2_Overdrive8_Setting_Set(_ctx, _adapter, set, outBuf);
        if (r < 0) throw new InvalidOperationException($"ADL a refusé le réglage (code {r}).");
    }

    // ---- ADL ----
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr MallocCallback(int size);
    static readonly MallocCallback Malloc = size => Marshal.AllocCoTaskMem(size); // gardé en champ statique : le pilote l'appelle plus tard

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct AdapterInfo
    {
        public int iSize, iAdapterIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strUDID;
        public int iBusNumber, iDeviceNumber, iFunctionNumber, iVendorID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAdapterName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDisplayName;
        public int iPresent, iExist;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDriverPath;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDriverPathExt;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strPNPString;
        public int iOSDisplayIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SingleInit { public int featureID, min, max, def; }

    const string Dll = "atiadlxx.dll";
    [DllImport(Dll, EntryPoint = "ADL2_Main_Control_Create")] static extern int Adl2_Main_Control_Create(MallocCallback cb, int enumConnected, out IntPtr ctx);
    [DllImport(Dll, EntryPoint = "ADL2_Adapter_NumberOfAdapters_Get")] static extern int Adl2_Adapter_NumberOfAdapters_Get(IntPtr ctx, out int n);
    [DllImport(Dll, EntryPoint = "ADL2_Adapter_AdapterInfo_Get")] static extern int Adl2_Adapter_AdapterInfo_Get(IntPtr ctx, IntPtr info, int size);
    [DllImport(Dll, EntryPoint = "ADL2_Adapter_Active_Get")] static extern int Adl2_Adapter_Active_Get(IntPtr ctx, int adapter, out int active);
    [DllImport(Dll, EntryPoint = "ADL2_Overdrive_Caps")] static extern int Adl2_Overdrive_Caps(IntPtr ctx, int adapter, out int supported, out int enabled, out int version);
    [DllImport(Dll, EntryPoint = "ADL2_Overdrive8_Init_SettingX2_Get")] static extern int Adl2_Overdrive8_Init_SettingX2_Get(IntPtr ctx, int adapter, out int caps, out int count, out IntPtr list);
    [DllImport(Dll, EntryPoint = "ADL2_Overdrive8_Current_SettingX2_Get")] static extern int Adl2_Overdrive8_Current_SettingX2_Get(IntPtr ctx, int adapter, out int count, out IntPtr list);
    [DllImport(Dll, EntryPoint = "ADL2_Overdrive8_Setting_Set")] static extern int Adl2_Overdrive8_Setting_Set(IntPtr ctx, int adapter, int[] set, [Out] int[] current);
}
