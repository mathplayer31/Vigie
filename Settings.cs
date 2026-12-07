using System.IO;
using System.Text.Json;

namespace Vigie;

enum FanMode { Auto, Fixed, Curve }
enum FanRole { NonDefini, Processeur, Pompe, Radiateur, Boitier, CarteGraphique }
enum CurveKind { Graph, Mix }

/// <summary>Courbe partagée, choisie par un ou plusieurs ventilateurs (comme dans FanControl).</summary>
sealed class FanCurve
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Courbe";
    public CurveKind Kind { get; set; }
    /// <summary>Graphique : identifiant LibreHardwareMonitor de la sonde de température.</summary>
    public string? SourceId { get; set; }
    /// <summary>Points [température °C, vitesse %], triés par température, modifiés sur place (lus par le thread d'échantillonnage).</summary>
    public double[][] Points { get; set; } = FanConfig.DefaultPoints();
    /// <summary>Écart de température (°C) à franchir avant de redescendre : évite le pompage du ventilateur.</summary>
    public double Hysteresis { get; set; } = 2;
    /// <summary>Mix : identifiants des courbes graphiques dont on prend la plus haute valeur.</summary>
    public List<string> MixOf { get; set; } = new();

    public double Evaluate(double temp) => FanConfig.Interpolate(Points, temp);

    /// <summary>Température retenue : la montée s'applique tout de suite, la descente seulement au-delà de l'hystérésis.</summary>
    public static double Hyst(double temp, double? last, double hysteresis) =>
        last is double l && temp < l && temp > l - hysteresis ? l : temp;
}

sealed class FanConfig
{
    public FanMode Mode { get; set; } = FanMode.Auto;
    public int FixedPercent { get; set; } = 50;
    public string? CurveId { get; set; }
    /// <summary>Nom donné par l'utilisateur (null : nom du capteur).</summary>
    public string? Name { get; set; }
    public FanRole Role { get; set; }
    /// <summary>Ancien format (une courbe par ventilateur), repris dans AppSettings.Curves au chargement.</summary>
    public string? SourceId { get; set; }
    public double[][] Curve { get; set; } = DefaultPoints();

    public static double[][] DefaultPoints() => new[] { new[] { 30.0, 30 }, new[] { 50.0, 40 }, new[] { 65.0, 60 }, new[] { 75.0, 80 }, new[] { 85.0, 100 } };

    public double Evaluate(double temp) => Interpolate(Curve, temp);

    /// <summary>Interpolation linéaire, bornée aux extrémités.</summary>
    public static double Interpolate(double[][] c, double temp)
    {
        if (temp <= c[0][0]) return c[0][1];
        for (int i = 1; i < c.Length; i++)
            if (temp <= c[i][0])
            {
                double t = (temp - c[i - 1][0]) / Math.Max(0.001, c[i][0] - c[i - 1][0]);
                return c[i - 1][1] + t * (c[i][1] - c[i - 1][1]);
            }
        return c[^1][1];
    }
}

sealed class GpuProfile
{
    public string Name { get; set; } = "";
    public int CoreOffsetMHz { get; set; }
    public int MemOffsetMHz { get; set; }
    public double PowerPercent { get; set; } = 100;
}

sealed class AppSettings
{
    static readonly string Path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vigie", "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public List<GpuProfile> GpuProfiles { get; set; } = new();
    public FanConfig GpuFan { get; set; } = new();
    /// <summary>Avertissement de l'onglet Overclocking accepté une fois pour toutes.</summary>
    public bool OcWarningAccepted { get; set; }
    /// <summary>Ventilateurs carte mère, par identifiant du capteur Control.</summary>
    public Dictionary<string, FanConfig> Fans { get; set; } = new();
    /// <summary>Remplacée en bloc à chaque modification (lecture sans verrou par le thread d'échantillonnage).</summary>
    public List<FanCurve> Curves { get; set; } = new();

    public static AppSettings Current { get; } = Load();

    static AppSettings Load()
    {
        AppSettings s;
        try { s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path), Json) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { s = new(); }
        s.Migrate();
        return s;
    }

    /// <summary>Ancienne version : chaque ventilateur en mode courbe avait sa propre courbe ; on en fait des courbes partagées.</summary>
    void Migrate()
    {
        var curves = Curves.ToList();
        foreach (var (cfg, gpu) in Fans.Values.Select(f => (f, false)).Append((GpuFan, true)))
        {
            if (cfg.Mode != FanMode.Curve || cfg.CurveId != null) continue;
            // GPU : la sonde (température GPU) est renseignée par l'onglet Ventilateurs dès qu'il la voit
            var c = new FanCurve { Name = gpu ? "Carte graphique (ancienne)" : $"Courbe {curves.Count + 1}", SourceId = cfg.SourceId, Points = cfg.Curve };
            curves.Add(c);
            cfg.CurveId = c.Id;
        }
        Curves = curves;
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, Path, true); // écriture atomique : un crash ne corrompt pas les profils
    }
}
