using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Vigie;

/// <summary>
/// Remplace le Gestionnaire des tâches par Vigie (clic droit sur la barre des tâches, Ctrl+Maj+Échap), comme Process Explorer :
/// clé « Image File Execution Options\taskmgr.exe », valeur Debugger. Windows lance alors « Vigie.exe C:\...\Taskmgr.exe ».
/// </summary>
static class TaskManagerSwap
{
    const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe";
    static string Marker => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vigie", "open-real-taskmgr");

    public static string? Debugger
    {
        get { using var k = Registry.LocalMachine.OpenSubKey(Key); return k?.GetValue("Debugger") as string; }
    }

    public static bool IsReplaced => Debugger?.Contains("Vigie", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Copie fixe de Vigie visée par le remplacement : l'exe d'origine peut être déplacé ou supprimé sans casser le Gestionnaire.</summary>
    public static string Installed => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vigie", "Vigie.exe");

    /// <summary>Admin requis (HKLM). Pointe vers la copie fixe, mise à jour depuis l'exe en cours.</summary>
    public static void Set(bool on)
    {
        if (on) Install();
        using var k = Registry.LocalMachine.CreateSubKey(Key, true);
        if (on) k.SetValue("Debugger", $"\"{Installed}\"");
        else k.DeleteValue("Debugger", false);
    }

    /// <summary>
    /// Met la copie fixe à jour depuis l'exe en cours s'il est plus récent (jamais de retour en arrière).
    /// Si l'ancienne copie tourne, elle est renommée (Windows l'autorise pour un exe en cours) puis remplacée. false = échec.
    /// </summary>
    internal static bool Install()
    {
        var src = Environment.ProcessPath!;
        if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(Installed), StringComparison.OrdinalIgnoreCase)) return true;
        var s = new FileInfo(src); var d = new FileInfo(Installed);
        var old = Path.ChangeExtension(Installed, ".old.exe");
        try
        {
            if (File.Exists(old)) File.Delete(old); // ancienne version fermée depuis : on fait le ménage
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // encore en cours d'exécution
        if (d.Exists && s.LastWriteTimeUtc <= d.LastWriteTimeUtc) return true;
        try
        {
            Directory.CreateDirectory(d.DirectoryName!);
            try { File.Copy(src, Installed, true); }
            catch (IOException) when (d.Exists && !File.Exists(old))
            {
                File.Move(Installed, old); // l'ancienne copie tourne : elle continue depuis son nouveau nom
                File.Copy(src, Installed, true);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Au démarrage, si le remplacement est actif : garde la copie fixe à jour et, en admin, répare une clé qui pointe ailleurs (ancien exe déplacé).</summary>
    public static void Refresh()
    {
        try
        {
            if (!IsReplaced || !Install()) return;
            if (Sampler.IsAdmin && Debugger!.Trim('"') != Installed) Set(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    /// <summary>Vigie lancé par Windows à la place du Gestionnaire (son chemin est passé en argument).</summary>
    public static bool LaunchedAsTaskManager(string[] args) => args.Any(a => a.EndsWith("taskmgr.exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>Ouvre le vrai Gestionnaire des tâches, même quand Vigie le remplace.</summary>
    public static void OpenReal()
    {
        if (!IsReplaced) { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); return; }
        if (StartBypassingSwap()) return;
        // Sans droits admin, Windows refuse de lancer Taskmgr directement : on passe par le shell (qui l'élève),
        // il relance Vigie à sa place, et ce Vigie-là voit la consigne et ouvre le vrai Gestionnaire.
        Directory.CreateDirectory(Path.GetDirectoryName(Marker)!);
        File.WriteAllText(Marker, DateTime.UtcNow.ToString("O"));
        Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
    }

    /// <summary>Au démarrage : si une consigne récente demande le vrai Gestionnaire, l'ouvre et renvoie true (ce Vigie doit se fermer).</summary>
    public static bool HandleOpenRealRequest(string[] args)
    {
        if (!LaunchedAsTaskManager(args) || !File.Exists(Marker)) return false;
        bool fresh = DateTime.UtcNow - File.GetLastWriteTimeUtc(Marker) < TimeSpan.FromSeconds(15);
        File.Delete(Marker);
        return fresh && StartBypassingSwap();
    }

    // Un processus créé en mode débogage échappe à la redirection « Debugger » ; on se détache aussitôt.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO { public int cb; public string? lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string? app, string? cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern bool DebugActiveProcessStop(int pid);
    [DllImport("kernel32.dll")] static extern bool DebugSetProcessKillOnExit(bool kill);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    const uint DEBUG_ONLY_THIS_PROCESS = 0x2;

    static bool StartBypassingSwap()
    {
        var exe = Path.Combine(Environment.SystemDirectory, "Taskmgr.exe");
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        if (!CreateProcess(exe, null, IntPtr.Zero, IntPtr.Zero, false, DEBUG_ONLY_THIS_PROCESS, IntPtr.Zero, null, ref si, out var pi))
            return false; // ERROR_ELEVATION_REQUIRED hors admin
        DebugSetProcessKillOnExit(false);
        DebugActiveProcessStop(pi.dwProcessId);
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return true;
    }
}
