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
        // Avant l'instance unique : un Vigie plus récent met la copie fixe à jour même si l'ancienne version est ouverte
        if (!e.Args.Contains("--snap")) TaskManagerSwap.Refresh();
        // Admin par défaut : la tâche planifiée relance Vigie élevé (avant le verrou d'instance unique, que la nouvelle instance doit prendre)
        if (!e.Args.Contains("--snap") && AutoElevate.Relay()) { Environment.Exit(0); return; }
        if (!e.Args.Contains("--snap") && !IsFirstInstance()) { Environment.Exit(0); return; }
        Sampler = new Sampler();
        FanService.Register(Sampler);
        base.OnStartup(e);
    }

    /// <summary>Une seule fenêtre Vigie, comme le Gestionnaire des tâches : un second lancement ramène la première au premier plan.</summary>
    static bool IsFirstInstance()
    {
        if (TryTakeInstance()) return true;
        // Ancienne version remplacée par une mise à jour : on la ferme pour prendre sa place
        foreach (var old in Process.GetProcessesByName("Vigie.old"))
        {
            // CloseMainWindow est refusé si elle tourne en admin et nous non
            try { if (old.CloseMainWindow()) old.WaitForExit(5000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            if (!old.HasExited)
            {
                MessageBox.Show("Une nouvelle version de Vigie est installée. Fermez la fenêtre Vigie ouverte, puis relancez Vigie.", "Vigie");
                return false;
            }
        }
        if (TryTakeInstance()) return true;
        var me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("Vigie").Where(p => p.Id != me && p.MainWindowHandle != IntPtr.Zero))
        {
            ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
            SetForegroundWindow(p.MainWindowHandle);
        }
        return false;
    }

    static bool TryTakeInstance()
    {
        try
        {
            _single?.Dispose();
            _single = new Mutex(true, @"Local\Vigie.Instance", out bool created);
            return created;
        }
        catch (UnauthorizedAccessException) { return false; } // mutex créé par un Vigie administrateur : il existe donc
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Sampler?.Dispose();
        base.OnExit(e);
    }
}
