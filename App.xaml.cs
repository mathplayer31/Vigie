using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace Vigie;

public partial class App : Application
{
    internal static Sampler Sampler = null!;
    static Mutex? _single;

    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains("--selftest")) Environment.Exit(SelfTest.Run());
        // Lancé par Windows à la place du Gestionnaire, avec la consigne d'ouvrir le vrai : on l'ouvre et on s'arrête là
        if (TaskManagerSwap.HandleOpenRealRequest(e.Args)) { Environment.Exit(0); return; }
        // Relance en admin : attendre que l'ancienne fenêtre se ferme pour reprendre la place d'instance unique
        int r = Array.IndexOf(e.Args, "--relaunch");
        if (r >= 0 && r + 1 < e.Args.Length && int.TryParse(e.Args[r + 1], out var oldPid))
            try { using var old = Process.GetProcessById(oldPid); old.WaitForExit(10000); } catch (ArgumentException) { }
        // Admin par défaut : la tâche planifiée relance Vigie élevé (avant le verrou d'instance unique, que la nouvelle instance doit prendre)
        if (!e.Args.Contains("--snap") && AutoElevate.Relay()) { Environment.Exit(0); return; }
        if (!e.Args.Contains("--snap") && !IsFirstInstance()) { Environment.Exit(0); return; }
        if (!e.Args.Contains("--snap")) TaskManagerSwap.Refresh();
        Sampler = new Sampler();
        FanService.Register(Sampler);
        base.OnStartup(e);
    }

    /// <summary>Une seule fenêtre Vigie, comme le Gestionnaire des tâches : un second lancement ramène la première au premier plan.</summary>
    static bool IsFirstInstance()
    {
        try
        {
            _single = new Mutex(true, @"Local\Vigie.Instance", out bool created);
            if (created) return true;
        }
        catch (UnauthorizedAccessException) { } // mutex créé par un Vigie administrateur : il existe donc
        var me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("Vigie").Where(p => p.Id != me && p.MainWindowHandle != IntPtr.Zero))
        {
            ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
            SetForegroundWindow(p.MainWindowHandle);
        }
        return false;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Sampler?.Dispose();
        base.OnExit(e);
    }
}
