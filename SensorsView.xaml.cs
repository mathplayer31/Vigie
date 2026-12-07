using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Media;
using LibreHardwareMonitor.Hardware;
using Wpf.Ui.Controls;

namespace Vigie;

/// <summary>Sous-volet d'un composant : tous ses capteurs d'un même type (températures, fréquences...).</summary>
sealed class TypeGroup : Observable
{
    public required SensorType Type { get; init; }
    public required string Name { get; init; }
    public required SymbolRegular Icon { get; init; }
    public required Brush Color { get; init; }
    public ObservableCollection<SensorRow> Rows { get; } = new();
    bool _expanded; // fermé par défaut : la valeur globale suffit, on déplie au besoin
    public bool IsExpanded { get => _expanded; set { if (Set(ref _expanded, value)) Raise(nameof(CollapsedText)); } }
    public string CountText => Rows.Count > 1 ? $"{Rows.Count}" : "";
    /// <summary>Valeur globale (max, moyenne ou total selon le type), affichée seulement volet fermé.</summary>
    public string Summary { get; set; } = "";
    public string CollapsedText => _expanded ? "" : Summary;
    public void Refresh() { Raise(nameof(CountText)); Raise(nameof(CollapsedText)); }
}

sealed class SensorGroup : Observable
{
    public required string Name { get; init; }
    public required string Kind { get; init; }
    public required SymbolRegular Icon { get; init; }
    /// <summary>Lettre de lecteur pour les disques (ordre de Windows : C, D, F), vide sinon.</summary>
    public string DiskKey { get; init; } = "";
    public ObservableCollection<TypeGroup> Types { get; } = new();
    public Dictionary<string, SensorRow> ById { get; } = new();
    bool _expanded;
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }
    string _summary = "";
    public string Summary { get => _summary; set => Set(ref _summary, value); }
}

public partial class SensorsView : UserControl
{
    readonly ObservableCollection<SensorGroup> _groups = new();
    readonly Dictionary<string, SensorGroup> _byName = new();

    public SensorsView()
    {
        InitializeComponent();
        Groups.ItemsSource = _groups;
        App.Sampler.Updated += OnUpdate;
        OnUpdate(App.Sampler.Last);
    }

    void OnUpdate(Snapshot s)
    {
        foreach (var hw in s.Sensors.GroupBy(x => x.Hardware))
        {
            if (!_byName.TryGetValue(hw.Key, out var g))
            {
                var (kind, icon) = Describe(hw.First().HwType);
                var letters = hw.First().HwType == HardwareType.Storage ? s.Storage.FirstOrDefault(d => d.Model == hw.Key)?.Letters : null;
                _byName[hw.Key] = g = new SensorGroup { Name = hw.Key, Kind = kind, Icon = icon, IsExpanded = _groups.Count == 0, DiskKey = letters is null or "" ? (letters == null ? "" : "~") : letters };
                int at = g.DiskKey == "" ? _groups.Count : _groups.TakeWhile(x => x.DiskKey == "" || string.CompareOrdinal(x.DiskKey, g.DiskKey) <= 0).Count();
                _groups.Insert(at, g);
            }
            foreach (var byType in hw.Where(x => !x.Name.Contains("TjMax")).GroupBy(x => x.Type).OrderBy(t => Rank(t.Key)))
            {
                var tg = g.Types.FirstOrDefault(t => t.Type == byType.Key);
                if (tg == null)
                {
                    var (name, icon, color) = TypeStyle(byType.Key);
                    tg = new TypeGroup { Type = byType.Key, Name = name, Icon = icon, Color = color };
                    // Insertion à sa place dans l'ordre des types, même si le type apparaît plus tard
                    int at = g.Types.TakeWhile(t => Rank(t.Type) < Rank(byType.Key)).Count();
                    g.Types.Insert(at, tg);
                }
                SensorRow.Sync(tg.Rows, g.ById, byType);
                tg.Summary = Aggregate(byType.Key, byType.ToList()) is var (label, v) && v != null ? $"{label} {Fmt.Sensor(byType.Key, v)}" : "";
                tg.Refresh();
            }
            // En-tête du composant : température max, consommation, charge et tension, lisibles volet fermé
            var parts = new[] { SensorType.Temperature, SensorType.Power, SensorType.Load, SensorType.Voltage }
                .Select(t => Aggregate(t, hw.Where(x => x.Type == t).ToList()).Value is float v ? Fmt.Sensor(t, v) : null)
                .Where(x => x != null).Append($"{g.ById.Count} capteurs");
            g.Summary = string.Join("     ", parts);
        }
    }

    /// <summary>Valeur représentative d'un groupe de capteurs du même type.</summary>
    static (string Label, float? Value) Aggregate(SensorType type, List<SensorInfo> all)
    {
        var xs = all.Where(x => x.Value != null && !(type == SensorType.Power && x.Value <= 0) && !x.Name.Contains("TjMax") && !x.Name.Contains("Distance")
                                && !x.Name.Contains("Warning") && !x.Name.Contains("Critical")).ToList();
        if (xs.Count == 0) return ("", null);
        SensorInfo? Named(params string[] keys) => keys.Select(k => xs.FirstOrDefault(x => x.Name.Contains(k))).FirstOrDefault(x => x != null);
        float Avg(IEnumerable<SensorInfo> s) => s.Any() ? s.Average(x => x.Value!.Value) : xs.Average(x => x.Value!.Value);
        return type switch
        {
            SensorType.Temperature => ("max", xs.Max(x => x.Value)),
            SensorType.Clock => ("moy.", Avg(xs.Where(x => x.Name.Contains("Core") && x.Value > 0))),
            SensorType.Fan or SensorType.Control => ("moy.", Avg(xs.Where(x => x.Value > 0))),
            SensorType.Power => ("", (Named("Package", "Total") ?? xs[0]).Value),
            SensorType.Load => Named("Total", "GPU Core") is { } l ? ("", l.Value) : ("moy.", Avg(xs)),
            SensorType.Voltage => ("", (Named("Core", "Vcore", "CPU") ?? xs[0]).Value),
            _ => ("", xs[0].Value),
        };
    }

    static readonly SensorType[] Order = { SensorType.Temperature, SensorType.Clock, SensorType.Power, SensorType.Voltage, SensorType.Current, SensorType.Fan, SensorType.Control, SensorType.Load };
    static int Rank(SensorType t) => Array.IndexOf(Order, t) is var i && i >= 0 ? i : 99;

    static Brush B(byte r, byte g, byte b) { var x = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    static (string, SymbolRegular, Brush) TypeStyle(SensorType t) => t switch
    {
        SensorType.Temperature => ("Températures", SymbolRegular.Temperature24, B(0xFF, 0x7A, 0x59)),
        SensorType.Clock => ("Fréquences", SymbolRegular.TopSpeed24, B(0x4C, 0xC2, 0xFF)),
        SensorType.Power => ("Consommation", SymbolRegular.Flash24, B(0xFF, 0xD5, 0x4F)),
        SensorType.Voltage => ("Tensions", SymbolRegular.PlugConnected24, B(0x6C, 0xCB, 0x5F)),
        SensorType.Current => ("Courants", SymbolRegular.Pulse24, B(0x6C, 0xCB, 0x5F)),
        SensorType.Fan => ("Ventilateurs", SymbolRegular.WeatherSqualls24, B(0x4D, 0xD0, 0xE1)),
        SensorType.Control => ("Commande des ventilateurs", SymbolRegular.Options24, B(0x4D, 0xD0, 0xE1)),
        SensorType.Load => ("Charges", SymbolRegular.DataUsage24, B(0xB9, 0x87, 0xFF)),
        SensorType.Data or SensorType.SmallData => ("Données", SymbolRegular.Database24, B(0xC0, 0xC0, 0xC0)),
        SensorType.Throughput => ("Débits", SymbolRegular.ArrowSwap24, B(0xFF, 0xB3, 0x47)),
        SensorType.Level => ("Niveaux", SymbolRegular.Gauge24, B(0xC0, 0xC0, 0xC0)),
        _ => (t.ToString(), SymbolRegular.Info24, B(0xC0, 0xC0, 0xC0)),
    };

    static (string, SymbolRegular) Describe(HardwareType t) => t switch
    {
        HardwareType.Cpu => ("Processeur", SymbolRegular.DeveloperBoard24),
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => ("Carte graphique", SymbolRegular.Games24),
        HardwareType.Motherboard => ("Carte mère", SymbolRegular.Board24),
        HardwareType.SuperIO or HardwareType.EmbeddedController => ("Puce de la carte mère : ventilateurs, tensions", SymbolRegular.WeatherSqualls24),
        HardwareType.Storage => ("Stockage", SymbolRegular.HardDrive20),
        HardwareType.Memory => ("Mémoire", SymbolRegular.Ram20),
        _ => (t.ToString(), SymbolRegular.Temperature24),
    };
}
