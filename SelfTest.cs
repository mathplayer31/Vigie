namespace Vigie;

/// <summary>Vigie.exe --selftest : vérifie la logique pure (courbes, bornes de sécurité). Code de sortie 0 = OK.</summary>
static class SelfTest
{
    public static int Run()
    {
        var fails = new List<string>();
        void Check(bool ok, string what) { if (!ok) fails.Add(what); }

        var f = new FanConfig { Curve = new[] { new[] { 30.0, 30 }, new[] { 50.0, 50 }, new[] { 80.0, 100 } } };
        Check(f.Evaluate(10) == 30, "courbe sous le premier point");
        Check(f.Evaluate(40) == 40, "interpolation 40 °C");
        Check(Math.Abs(f.Evaluate(65) - 75) < 1e-9, "interpolation 65 °C");
        Check(f.Evaluate(95) == 100, "courbe au-delà du dernier point");
        Check(FanCurve.Hyst(60, 58, 2) == 60, "hystérésis : la montée passe tout de suite");
        Check(FanCurve.Hyst(57, 58, 2) == 58, "hystérésis : petite baisse ignorée");
        Check(FanCurve.Hyst(55, 58, 2) == 55, "hystérésis : baisse franche appliquée");
        Check(FanCurve.Hyst(40, null, 2) == 40, "hystérésis : premier échantillon");
        Check(StartupView.ExeOf("\"C:\\Program Files\\A B\\x.exe\" --min") == @"C:\Program Files\A B\x.exe", "démarrage : chemin entre guillemets");
        Check(StartupView.ExeOf(@"C:\Tools\y.exe -silent") == @"C:\Tools\y.exe", "démarrage : chemin sans guillemets");
        Check(DiskUsage.Classify(@"C:\Windows\System32", "a.dll") == DiskUsage.System, "espace : Windows");
        Check(DiskUsage.Classify(@"D:\SteamLibrary\steamapps\common\X", "x.pak") == DiskUsage.Games, "espace : jeux Steam");
        Check(DiskUsage.Classify(@"C:\Users\a\Videos", "film.MKV") == DiskUsage.Videos, "espace : vidéo");
        Check(DiskUsage.Classify(@"C:\Program Files\App", "logo.png") == DiskUsage.Apps, "espace : image d'un programme");
        Check(DiskUsage.Classify(@"C:\", "notes.bin") == DiskUsage.Other, "espace : autre");
        Check(StartupView.ApprovedValue(true, DateTime.Now)[0] == 2 && StartupView.ApprovedValue(false, DateTime.Now)[0] == 3, "démarrage : octet activé / désactivé");

        var task = System.Xml.Linq.XDocument.Parse(AutoElevate.TaskXml(@"C:\A & B\Vigie.exe", @"PC\moi")).ToString();
        Check(task.Contains("HighestAvailable") && task.Contains("PT0S") && task.Contains(@"C:\A &amp; B\Vigie.exe"), "admin auto : tâche planifiée valide");

        var range = new OcRange(-1000, 1500, 100);
        Check(range.Clamp(9999) == 1500 && range.Clamp(-9999) == -1000 && range.Clamp(42) == 42, "OC : bornes du pilote");

        Check(Fmt.Bytes(1536) == $"{1.5:0.0} Ko", "format octets");

        foreach (var x in fails) Console.Error.WriteLine("ÉCHEC : " + x);
        return fails.Count;
    }
}
