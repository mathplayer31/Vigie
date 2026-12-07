using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using LibreHardwareMonitor.Hardware;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Vigie;

record TempSource(string Id, string Label);

/// <summary>Une courbe de la bibliothèque, telle qu'affichée et éditée.</summary>
sealed class CurveVm : Observable
{
    public required FanCurve C { get; init; }
    public List<TempSource> Sources { get; set; } = new();
    public ObservableCollection<MixItem> MixItems { get; } = new();

    public string Id => C.Id;
    public string Name { get => C.Name; set { C.Name = value; FanVm.Save(); Raise(nameof(Name)); } }
    public SymbolRegular Icon => C.Kind == CurveKind.Mix ? SymbolRegular.BranchFork24 : SymbolRegular.DataLine24;
    public string KindText => C.Kind == CurveKind.Mix ? "Mix (la plus haute)" : "Graphique";
    public Visibility GraphVisibility => C.Kind == CurveKind.Graph ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MixVisibility => C.Kind == CurveKind.Mix ? Visibility.Visible : Visibility.Collapsed;
    public string? SourceId { get => C.SourceId; set { C.SourceId = value; FanVm.Save(); Raise(nameof(SourceId)); Raise(nameof(SourceText)); } }
    public string SourceText => C.Kind == CurveKind.Mix
        ? string.Join(" + ", MixItems.Where(m => m.IsChecked).Select(m => m.Target.Name)) is { Length: > 0 } s ? s : "aucune courbe cochée"
        : Sources.FirstOrDefault(x => x.Id == C.SourceId)?.Label ?? "sonde à choisir";
    public double Hysteresis { get => C.Hysteresis; set { C.Hysteresis = value; FanVm.Save(); Raise(nameof(Hysteresis)); } }

    double _temp = double.NaN;
    public double CurrentTemp { get => _temp; set => Set(ref _temp, value); }
    string _value = "";
    public string ValueText { get => _value; set => Set(ref _value, value); }
    bool _editing;
    public bool IsEditing { get => _editing; set => Set(ref _editing, value); }

    /// <summary>Cases à cocher d'un mix : toutes les courbes graphiques.</summary>
    public void SyncMix(IEnumerable<CurveVm> all)
    {
        MixItems.Clear();
        foreach (var g in all.Where(x => x.C.Kind == CurveKind.Graph)) MixItems.Add(new MixItem { Owner = this, Target = g });
        Raise(nameof(SourceText));
    }
    public void RaiseSource() => Raise(nameof(SourceText));
}

sealed class MixItem : Observable
{
    public required CurveVm Owner { get; init; }
    public required CurveVm Target { get; init; }
    public bool IsChecked
    {
        get => Owner.C.MixOf.Contains(Target.Id);
        set
        {
            // Liste remplacée en bloc : le thread d'échantillonnage la lit sans verrou
            Owner.C.MixOf = value ? Owner.C.MixOf.Append(Target.Id).Distinct().ToList() : Owner.C.MixOf.Where(i => i != Target.Id).ToList();
            FanVm.Save();
            Raise(nameof(IsChecked));
            Owner.RaiseSource();
        }
    }
}

/// <summary>Une entrée du menu de pilotage d'un ventilateur : réglage d'origine, vitesse fixe ou une courbe.</summary>
sealed class Choice : Observable
{
    public required string Key { get; init; }
    public CurveVm? Curve { get; init; }
    public string Text { get; init; } = "";
    public string Label => Curve?.Name ?? Text;
    public void Refresh() => Raise(nameof(Label));
}

sealed class FanVm : Observable
{
    public const string AutoKey = "auto", FixedKey = "fixed";
    public static readonly string[] RoleNames = { "Rôle non défini", "Ventirad du processeur", "Pompe (AIO, watercooling)", "Ventilateur de radiateur", "Ventilateur de boîtier" };

    public required string Id { get; init; }
    /// <summary>Nom du capteur (prise de la carte mère) ou modèle de la carte graphique.</summary>
    public required string Header { get; init; }
    public required FanConfig Config { get; init; }
    public required ObservableCollection<Choice> Choices { get; init; }
    public bool IsGpu { get; init; }
    public int MinPercent { get; init; }

    public string Name { get => Config.Name ?? (IsGpu ? Header.Replace("NVIDIA GeForce ", "").Replace("AMD Radeon ", "Radeon ") : Header); set { Config.Name = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); Save(); Raise(nameof(Name)); } }
    public FanRole Role { get => Config.Role; set { Config.Role = value; Save(); Raise(nameof(Role)); Raise(nameof(RoleIcon)); Raise(nameof(Subtitle)); } }
    public string Subtitle => IsGpu ? "Ventilateurs de la carte graphique (pilote)"
        : Config.Role == FanRole.NonDefini ? $"Prise {Header}" : (int)Config.Role < RoleNames.Length ? $"{RoleNames[(int)Config.Role]}, prise {Header}" : $"Prise {Header}";
    public SymbolRegular RoleIcon => IsGpu ? SymbolRegular.Games24 : Config.Role switch
    {
        FanRole.Processeur => SymbolRegular.DeveloperBoard24,
        FanRole.Pompe => SymbolRegular.Drop24,
        FanRole.Radiateur => SymbolRegular.Temperature24,
        FanRole.Boitier => SymbolRegular.Box24,
        _ => SymbolRegular.WeatherSqualls24,
    };

    /// <summary>Clé du choix courant : « auto », « fixed » ou l'identifiant d'une courbe.</summary>
    public string? ChoiceKey
    {
        get => Config.Mode switch { FanMode.Fixed => FixedKey, FanMode.Curve => Config.CurveId, _ => AutoKey };
        set
        {
            if (value == null) return; // liste des choix en cours de reconstruction
            Config.Mode = value switch { AutoKey => FanMode.Auto, FixedKey => FanMode.Fixed, _ => FanMode.Curve };
            if (Config.Mode == FanMode.Curve) Config.CurveId = value;
            Save();
            Raise(nameof(ChoiceKey)); Raise(nameof(FixedVisibility));
        }
    }
    public void SetAuto() => ChoiceKey = AutoKey;
    public int FixedPercent { get => Math.Max(Config.FixedPercent, MinPercent); set { Config.FixedPercent = value; Save(); Raise(nameof(FixedPercent)); } }
    public Visibility FixedVisibility => Config.Mode == FanMode.Fixed ? Visibility.Visible : Visibility.Collapsed;

    string _rpm = "", _pct = "", _status = "";
    double _opacity = 1;
    public string RpmText { get => _rpm; set => Set(ref _rpm, value); }
    public string PercentText { get => _pct; set => Set(ref _pct, value); }
    /// <summary>Remarque utile (prise vide, courbe sans valeur...).</summary>
    public string StatusText { get => _status; set => Set(ref _status, value); }
    /// <summary>Tuile estompée pour une prise vide.</summary>
    public double Opacity { get => _opacity; set => Set(ref _opacity, value); }

    public static void Save() => AppSettings.Current.Save();
}

public partial class FansView : UserControl
{
    readonly ObservableCollection<FanVm> _fans = new();
    readonly ObservableCollection<CurveVm> _curves = new();
    readonly ObservableCollection<Choice> _choices = new();
    List<TempSource> _sources = new();
    bool _gpuAdded;

    public FansView()
    {
        InitializeComponent();
        List.ItemsSource = _fans;
        CurveList.ItemsSource = _curves;
        App.Sampler.Updated += OnUpdate;
        OnUpdate(App.Sampler.Last);
    }

    void OnUpdate(Snapshot s)
    {
        var controls = s.Sensors.Where(FanService.IsBoardFan).ToList();
        if (_sources.Count == 0 && s.Sensors.Count > 0) BuildCurves(s);
        if (_fans.Count(f => !f.IsGpu) == 0 && controls.Count > 0) BuildBoardFans(s, controls);
        if (!_gpuAdded && FanService.Gpu is { } gpu)
        {
            _gpuAdded = true;
            _fans.Insert(0, new FanVm { Id = FanService.GpuId, Header = gpu.Name, Config = AppSettings.Current.GpuFan, Choices = _choices, IsGpu = true, MinPercent = (int)gpu.FanMinLevel });
        }
        Empty.Visibility = _fans.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = !Sampler.IsAdmin
            ? "Le réglage des ventilateurs nécessite les droits administrateur : utilisez « Relancer en admin »."
            : "Aucun ventilateur pilotable détecté. LibreHardwareMonitor a besoin du pilote PawnIO (pawnio.eu) pour accéder à la puce de la carte mère ; installez-le puis relancez Vigie.";

        var values = FanService.Values;
        foreach (var c in _curves)
        {
            c.CurrentTemp = s.Sensors.FirstOrDefault(x => x.Id == c.C.SourceId)?.Value is float t ? t : double.NaN;
            c.ValueText = values.TryGetValue(c.Id, out var v)
                ? c.C.Kind == CurveKind.Graph ? $"{c.CurrentTemp:0} °C   {v:0} %" : $"{v:0} %"
                : "sans valeur";
        }

        foreach (var f in _fans)
        {
            List<float> rpms;
            float? pct;
            if (f.IsGpu)
            {
                rpms = s.Sensors.Where(x => x.HwType is HardwareType.GpuNvidia or HardwareType.GpuAmd && x.Type == SensorType.Fan).Select(x => x.Value ?? 0).ToList();
                pct = s.Sensors.FirstOrDefault(x => x.HwType is HardwareType.GpuNvidia or HardwareType.GpuAmd && x.Type == SensorType.Control)?.Value;
            }
            else
            {
                rpms = s.Sensors.Where(x => x.Id == f.Id.Replace("/control/", "/fan/")).Select(x => x.Value ?? 0).ToList();
                pct = s.Sensors.FirstOrDefault(x => x.Id == f.Id)?.Value;
            }
            f.RpmText = rpms.Count > 0 ? string.Join(" / ", rpms.Select(r => $"{r:0}")) + " tr/min" : "";
            f.PercentText = pct is float p ? $"{p:0} %" : "";
            bool stopped = rpms.Count > 0 && rpms.All(r => r == 0);
            f.Opacity = stopped && !f.IsGpu ? 0.55 : 1;
            f.StatusText = stopped
                ? f.IsGpu ? "À l'arrêt : le pilote coupe les ventilateurs au repos." : "0 tr/min : prise vide ou ventilateur à l'arrêt."
                : f.ChoiceKey is { } k && k != FanVm.AutoKey && k != FanVm.FixedKey && !values.ContainsKey(k) ? "Courbe sans valeur : réglage d'origine appliqué." : "";
        }
    }

    void BuildCurves(Snapshot s)
    {
        _sources = s.Sensors.Where(x => x.Type == SensorType.Temperature && x.Value is > 0 && !x.Name.Contains("TjMax"))
            .Select(x => new TempSource(x.Id, $"{x.Hardware} : {x.Name}")).ToList();
        string? Temp(Func<SensorInfo, bool> f) => s.Sensors.FirstOrDefault(x => x.Type == SensorType.Temperature && f(x))?.Id;
        var cpu = Temp(x => x.HwType == HardwareType.Cpu && x.Name.Contains("Package"));
        var gpu = Temp(x => x.HwType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel && x.Name == "GPU Core");

        var list = AppSettings.Current.Curves.ToList();
        foreach (var c in list.Where(c => c.Kind == CurveKind.Graph && c.SourceId == null)) c.SourceId = gpu; // courbe GPU reprise de l'ancienne version
        if (list.Count == 0)
        {
            // Point de départ : une courbe par composant chaud, et un mix pour les ventilateurs du boîtier
            var c1 = new FanCurve { Name = "Processeur", SourceId = cpu };
            var c2 = new FanCurve { Name = "Carte graphique", SourceId = gpu };
            list.AddRange(new[] { c1, c2, new FanCurve { Name = "Boîtier (max CPU / GPU)", Kind = CurveKind.Mix, MixOf = new() { c1.Id, c2.Id } } });
        }
        AppSettings.Current.Curves = list;
        AppSettings.Current.Save();
        foreach (var c in list) AddCurveVm(c);
        foreach (var c in _curves) c.SyncMix(_curves);
        SyncChoices();
        if (Environment.GetCommandLineArgs().Contains("--edit-curve")) Edit(_curves.FirstOrDefault()); // tests : éditeur ouvert
    }

    void AddCurveVm(FanCurve c)
    {
        var vm = new CurveVm { C = c, Sources = _sources };
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CurveVm.Name)) { foreach (var ch in _choices) ch.Refresh(); foreach (var x in _curves) x.RaiseSource(); } };
        _curves.Add(vm);
    }

    /// <summary>Choix communs à tous les ventilateurs : d'origine, fixe, puis chaque courbe.</summary>
    void SyncChoices()
    {
        if (_choices.Count == 0)
        {
            _choices.Add(new Choice { Key = FanVm.AutoKey, Text = "Réglage d'origine" });
            _choices.Add(new Choice { Key = FanVm.FixedKey, Text = "Vitesse fixe" });
        }
        foreach (var ch in _choices.Where(c => c.Curve != null && !_curves.Contains(c.Curve)).ToList()) _choices.Remove(ch);
        foreach (var c in _curves.Where(c => _choices.All(ch => ch.Curve != c))) _choices.Add(new Choice { Key = c.Id, Curve = c });
    }

    void BuildBoardFans(Snapshot s, List<SensorInfo> controls)
    {
        // Prises vides (0 tr/min) à la fin, pour voir d'abord les ventilateurs branchés
        foreach (var c in controls.OrderBy(c => s.Sensors.FirstOrDefault(x => x.Id == c.Id.Replace("/control/", "/fan/"))?.Value is > 0 ? 0 : 1))
        {
            if (!AppSettings.Current.Fans.TryGetValue(c.Id, out var cfg)) AppSettings.Current.Fans[c.Id] = cfg = new FanConfig();
            _fans.Add(new FanVm { Id = c.Id, Header = c.Name, Config = cfg, Choices = _choices });
        }
    }

    void AddCurve(CurveKind kind)
    {
        var c = new FanCurve { Kind = kind, Name = kind == CurveKind.Mix ? $"Mix {_curves.Count + 1}" : $"Courbe {_curves.Count + 1}", SourceId = _sources.FirstOrDefault()?.Id };
        AppSettings.Current.Curves = AppSettings.Current.Curves.Append(c).ToList();
        FanVm.Save();
        AddCurveVm(c);
        foreach (var x in _curves) x.SyncMix(_curves);
        SyncChoices();
        Edit(_curves[^1]);
    }

    void AddGraph_Click(object sender, RoutedEventArgs e) => AddCurve(CurveKind.Graph);
    void AddMix_Click(object sender, RoutedEventArgs e) => AddCurve(CurveKind.Mix);

    void Edit(CurveVm? vm)
    {
        foreach (var c in _curves) c.IsEditing = c == vm;
        Editor.DataContext = vm;
        Editor.Visibility = vm == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void Curve_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CurveVm vm) Edit(vm.IsEditing ? null : vm);
    }

    void CloseEditor_Click(object sender, RoutedEventArgs e) => Edit(null);

    void DeleteCurve_Click(object sender, RoutedEventArgs e)
    {
        if (Editor.DataContext is not CurveVm vm) return;
        // Les ventilateurs qui l'utilisaient repassent au réglage d'origine, et elle sort des mix
        foreach (var f in _fans.Where(f => f.ChoiceKey == vm.Id)) f.SetAuto();
        foreach (var c in AppSettings.Current.Curves.Where(c => c.MixOf.Contains(vm.Id))) c.MixOf = c.MixOf.Where(i => i != vm.Id).ToList();
        AppSettings.Current.Curves = AppSettings.Current.Curves.Where(c => c.Id != vm.Id).ToList();
        FanVm.Save();
        _curves.Remove(vm);
        foreach (var x in _curves) x.SyncMix(_curves);
        SyncChoices();
        Edit(null);
    }

    /// <summary>Menu « ... » d'une tuile : rôle et identification.</summary>
    void FanMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement b || b.DataContext is not FanVm f) return;
        var menu = new ContextMenu { PlacementTarget = b };
        var identify = new MenuItem { Header = "Identifier (100 % pendant 5 s)" };
        identify.Click += (_, _) => FanService.Identify[f.Id] = DateTime.UtcNow.AddSeconds(5);
        menu.Items.Add(identify);
        if (!f.IsGpu)
        {
            menu.Items.Add(new Separator());
            for (int i = 0; i < FanVm.RoleNames.Length; i++)
            {
                var role = (FanRole)i;
                var item = new MenuItem { Header = FanVm.RoleNames[i], IsCheckable = true, IsChecked = f.Role == role };
                item.Click += (_, _) => f.Role = role;
                menu.Items.Add(item);
            }
        }
        menu.IsOpen = true;
    }

    void Curve_Changed() => FanVm.Save();

    void ResetAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _fans) f.SetAuto();
    }
}
