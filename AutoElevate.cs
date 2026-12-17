using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace Vigie;

/// <summary>
/// Lancement en administrateur sans demande UAC : une tâche planifiée « niveau le plus élevé », créée une fois en admin.
/// Un lancement normal de Vigie la déclenche puis s'arrête ; Windows démarre alors la copie fixe avec les droits admin.
/// </summary>
static class AutoElevate
{
    const string TaskName = "Vigie (administrateur)";

    public static bool IsOn => Schtasks($"/query /tn \"{TaskName}\"") == 0;

    /// <summary>Admin requis (créer une tâche « niveau le plus élevé »).</summary>
    public static void Set(bool on)
    {
        if (!on)
        {
            if (Schtasks($"/delete /tn \"{TaskName}\" /f") != 0) throw new InvalidOperationException("Suppression de la tâche planifiée impossible.");
            return;
        }
        TaskManagerSwap.Install();
        var xml = Path.Combine(Path.GetTempPath(), $"vigie-task-{Environment.ProcessId}.xml");
        File.WriteAllText(xml, TaskXml(TaskManagerSwap.Installed, WindowsIdentity.GetCurrent().Name), Encoding.Unicode);
        try
        {
            if (Schtasks($"/create /tn \"{TaskName}\" /xml \"{xml}\" /f") != 0) throw new InvalidOperationException("Création de la tâche planifiée impossible.");
        }
        finally { File.Delete(xml); }
    }

    /// <summary>Au démarrage sans droits admin : met la copie fixe à jour et passe la main à la tâche. true = ce Vigie doit se fermer.</summary>
    public static bool Relay()
    {
        if (Sampler.IsAdmin || !IsOn) return false;
        TaskManagerSwap.Install();
        return Schtasks($"/run /tn \"{TaskName}\"") == 0;
    }

    /// <summary>Sans limite de durée (72 h par défaut), sur batterie aussi, priorité normale (7 par défaut, sous la normale).</summary>
    internal static string TaskXml(string exe, string user) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>Lance Vigie avec les droits administrateur, sans demande de Windows.</Description></RegistrationInfo>
          <Principals>
            <Principal id="Author">
              <UserId>{SecurityElement.Escape(user)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>4</Priority>
            <AllowStartOnDemand>true</AllowStartOnDemand>
          </Settings>
          <Actions Context="Author">
            <Exec><Command>{SecurityElement.Escape(exe)}</Command></Exec>
          </Actions>
        </Task>
        """;

    static int Schtasks(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode;
    }
}
