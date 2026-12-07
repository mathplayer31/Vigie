using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LibreHardwareMonitor.Hardware;

namespace Vigie;

/// <summary>Une ressource suivie (CPU, mémoire...) : sa carte de la liste et son panneau de détails.</summary>
sealed class Metric : Observable
{
    public required string Title { get; init; }
    public required Brush Brush { get; init; }
    public required Chart Mini { get; init; }
    public required Chart Big { get; init; }
    public StackPanel Detail { get; } = new();
    public TextBlock Model { get; } = new() { FontSize = 15, VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis };
    public WrapPanel Tiles { get; } = new() { Margin = new Thickness(0, 16, 0, 0) };
    public Grid Info { get; } = new();

    string _value = "", _sub = "";
    public string ValueText { get => _value; set => Set(ref _value, value); }
    public string SubText { get => _sub; set => Set(ref _sub, value); }

    readonly Dictionary<string, TextBlock> _tiles = new(), _info = new();

    /// <summary>Grande valeur temps réel, façon Gestionnaire des tâches.</summary>
    public void Tile(string label, string value)
    {
        if (!_tiles.TryGetValue(label, out var tb))
        {
            tb = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = (Brush)Application.Current.FindResource("TextFillColorPrimaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
            Tiles.Children.Add(new Border
            {
                Width = 178, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(8),
                Background = (Brush)Application.Current.FindResource("ControlFillColorDefaultBrush"),
                Child = new StackPanel { Children = { new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("Label") }, tb } },
            });
            _tiles[label] = tb;
        }
        tb.Text = value;
    }

    /// <summary>Ligne d'information (caractéristiques fixes ou peu changeantes).</summary>
    public void Line(string label, string value)
    {
        if (!_info.TryGetValue(label, out var tb))
        {
            if (Info.ColumnDefinitions.Count == 0)
            {
                Info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
                Info.ColumnDefinitions.Add(new ColumnDefinition());
            }
            int row = Info.RowDefinitions.Count;
            Info.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("Label"), FontSize = 13, Margin = new Thickness(0, 3, 0, 3) };
            tb = new TextBlock { Foreground = (Brush)Application.Current.FindResource("TextFillColorPrimaryBrush"), Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(l, row); Grid.SetRow(tb, row); Grid.SetColumn(tb, 1);
            Info.Children.Add(l); Info.Children.Add(tb);
            _info[label] = tb;
        }
        tb.Text = value;
    }
}

public partial class PerformanceView : UserControl
{
    readonly Metric _cpu, _mem, _net, _gpu;
    readonly ObservableCollection<Metric> _metrics = new();
    readonly Dictionary<int, Metric> _disks = new();
    string? _pendingDetail;
    readonly Chart[] _cores;
    readonly TextBlock[] _coreLabels;
    HardwareInfo? _hw;

    public PerformanceView()
    {
        InitializeComponent();
        _cpu = Make("Processeur", "CpuBrush", "Utilisation (%) sur 60 secondes", 100);
        _mem = Make("Mémoire", "MemBrush", "Mémoire utilisée (%) sur 60 secondes", 100);
        _net = Make("Réseau", "NetBrush", "Débit total, échelle automatique", 0);
        _gpu = Make("GPU", "GpuBrush", "Utilisation (%) sur 60 secondes", 100);
        _cpu.Model.Text = Sampler.CpuName;

        // Graphiques par cœur logique dans le détail CPU
        var eff = App.Sampler.CoreEfficiency;
        int maxEff = eff.Max();
        _cores = new Chart[eff.Length];
        _coreLabels = new TextBlock[eff.Length];
        var grid = new UniformGrid { Columns = 5, Margin = new Thickness(0, 4, 0, 0) };
        for (int i = 0; i < eff.Length; i++)
        {
            var kind = maxEff == 0 ? "" : eff[i] == maxEff ? "P" : "E";
            _coreLabels[i] = new TextBlock { Style = (Style)FindResource("Label"), FontSize = 11, Text = $"{kind}{i}", Tag = $"{kind}{i}" };
            _cores[i] = new Chart { Height = 46, Stroke = (Brush)FindResource("CpuBrush"), ShowGrid = false, Margin = new Thickness(0, 2, 0, 0) };
            grid.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 6, 8), Children = { _coreLabels[i], _cores[i] } });
        }
        _cpu.Detail.Children.Insert(3, new TextBlock { Text = "Par cœur logique (P = performance, E = efficacité)", Style = (Style)FindResource("Label"), Margin = new Thickness(0, 14, 0, 0) });
        _cpu.Detail.Children.Insert(4, grid);

        AddCpuTools();
        foreach (var m in new[] { _cpu, _mem, _net, _gpu }) _metrics.Add(m);
        List.ItemsSource = _metrics;
        List.SelectedIndex = 0;
        var args = Environment.GetCommandLineArgs(); // tests : --detail Mémoire, --detail "Disque 1"
        int d = Array.IndexOf(args, "--detail");
        if (d >= 0 && d + 1 < args.Length) _pendingDetail = args[d + 1];
        SelectPending();
        HardwareInfo.Current.ContinueWith(t => Dispatcher.InvokeAsync(() => _hw = t.Result), TaskContinuationOptions.OnlyOnRanToCompletion);
        App.Sampler.Updated += OnUpdate;
    }

    Metric Make(string title, string brushKey, string caption, double max)
    {
        var brush = (Brush)FindResource(brushKey);
        var m = new Metric
        {
            Title = title, Brush = brush,
            Mini = new Chart { Stroke = brush, Max = max, ShowGrid = false },
            Big = new Chart { Stroke = brush, Max = max, Height = 230 },
        };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(m.Model, Dock.Right);
        m.Model.Foreground = (Brush)FindResource("TextFillColorSecondaryBrush");
        header.Children.Add(m.Model);
        header.Children.Add(new TextBlock { Text = title, FontSize = 28, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("TextFillColorPrimaryBrush") });
        var cap = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var right = new TextBlock { Text = max > 0 ? $"{max:0} %" : "", Style = (Style)FindResource("Label") };
        DockPanel.SetDock(right, Dock.Right);
        cap.Children.Add(right);
        cap.Children.Add(new TextBlock { Text = caption, Style = (Style)FindResource("Label") });
        m.Detail.Children.Add(header);
        m.Detail.Children.Add(cap);
        m.Detail.Children.Add(m.Big);
        m.Detail.Children.Add(m.Tiles);
        m.Detail.Children.Add(new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 8, 0, 0), Child = m.Info });
        return m;
    }

    /// <summary>Boutons vers l'outil d'overclocking CPU du fabricant, s'il est installé (Vigie n'overclocke pas le CPU).</summary>
    void AddCpuTools()
    {
        var tools = new[] { ("Ouvrir Intel XTU", FindShortcut("Extreme Tuning")), ("Ouvrir Ryzen Master", FindShortcut("Ryzen Master")) }.Where(t => t.Item2 != null).ToList();
        var panel = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var (label, lnk) in tools)
        {
            var b = new Wpf.Ui.Controls.Button { Content = label, Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Open24), Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) => Process.Start(new ProcessStartInfo(lnk!) { UseShellExecute = true });
            panel.Children.Add(b);
        }
        if (tools.Count == 0) panel.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "Ni Intel XTU ni AMD Ryzen Master n'est installé : Vigie ne fait pas d'overclocking CPU direct." });
        _cpu.Detail.Children.Add(panel);
    }

    /// <summary>Cherche le raccourci du menu Démarrer : chemin d'installation stable quelle que soit la version.</summary>
    static string? FindShortcut(string name)
    {
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) })
        {
            try
            {
                var hit = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).FirstOrDefault(f => Path.GetFileName(f).Contains(name, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    void SelectPending()
    {
        if (_pendingDetail != null && _metrics.FirstOrDefault(m => m.Title.StartsWith(_pendingDetail)) is { } m) { List.SelectedItem = m; _pendingDetail = null; }
    }

    void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is not Metric m) return;
        Detail.Content = m.Detail;
        Detail.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase() });
    }

    static void Push(Metric m, double v) { m.Mini.Push(v); m.Big.Push(v); }

    /// <summary>Valeur d'un capteur formatée, ou la raison de son absence.</summary>
    static string Or(float? v, string format, string unit) =>
        v is float x ? x.ToString(format) + unit : Sampler.IsAdmin ? "indisponible" : "admin requis";

    void OnUpdate(Snapshot s)
    {
        if (s.Cores.Length == 0) return;
        UpdateCpu(s);
        UpdateMemory(s);
        UpdateDisks(s);
        UpdateNetwork(s);
        UpdateGpu(s);
    }

    void UpdateCpu(Snapshot s)
    {
        float? C(SensorType t, string n) => s.Find(HardwareType.Cpu, t, n);
        Push(_cpu, s.CpuTotal);
        for (int i = 0; i < _cores.Length && i < s.Cores.Length; i++)
        {
            _cores[i].Push(s.Cores[i]);
            _coreLabels[i].Text = $"{_coreLabels[i].Tag}  {s.Cores[i]:0} %";
        }
        double ghz = _hw is { CpuBaseMHz: > 0 } ? _hw.CpuBaseMHz * s.CpuPerfPct / 100 / 1000 : 0;
        var temp = C(SensorType.Temperature, "CPU Package");
        _cpu.ValueText = $"{s.CpuTotal:0} %";
        _cpu.SubText = (ghz > 0 ? $"{ghz:0.00} GHz" : "") + (temp is float t ? $"   {t:0} °C" : "");

        _cpu.Tile("Utilisation", $"{s.CpuTotal:0} %");
        _cpu.Tile("Vitesse", ghz > 0 ? $"{ghz:0.00} GHz" : "-");
        _cpu.Tile("Température", Or(temp, "0", " °C"));
        _cpu.Tile("Consommation", Or(Sampler.IsAdmin ? C(SensorType.Power, "CPU Package") : null, "0.0", " W")); // hors admin, LHM renvoie 0 W au lieu de « absent »
        _cpu.Tile("Tension cœurs", Or(C(SensorType.Voltage, "CPU Core"), "0.000", " V"));
        _cpu.Tile("Processus", $"{s.ProcessCount}");
        _cpu.Tile("Threads", $"{s.ThreadCount:N0}");
        _cpu.Tile("Handles", $"{s.HandleCount:N0}");
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        _cpu.Tile("Temps d'activité", $"{up.Days}:{up:hh\\:mm\\:ss}");

        var eff = App.Sampler.CoreEfficiency;
        int maxEff = eff.Max(), pThreads = eff.Count(e => e == maxEff);
        if (_hw != null)
        {
            _cpu.Line("Vitesse de base", $"{_hw.CpuBaseMHz / 1000.0:0.00} GHz");
            _cpu.Line("Sockets", $"{_hw.Sockets}");
            _cpu.Line("Cœurs", maxEff > 0 ? $"{_hw.CpuCores} ({pThreads / 2} P-cores, {_hw.CpuCores - pThreads / 2} E-cores)" : $"{_hw.CpuCores}");
            _cpu.Line("Processeurs logiques", $"{eff.Length}");
            if (_hw.L1KB > 0) _cpu.Line("Cache L1", Fmt.Bytes(_hw.L1KB * 1024));
            _cpu.Line("Cache L2", Fmt.Bytes(_hw.L2KB * 1024));
            _cpu.Line("Cache L3", Fmt.Bytes(_hw.L3KB * 1024));
        }
        var maxClock = s.Sensors.Where(x => x.HwType == HardwareType.Cpu && x.Type == SensorType.Clock && x.Name.Contains("Core")).Max(x => x.Value);
        if (maxClock is float mc) _cpu.Line("Fréquence max actuelle", $"{mc / 1000:0.00} GHz (cœur le plus rapide)");
    }

    void UpdateMemory(Snapshot s)
    {
        double pct = s.MemTotal == 0 ? 0 : 100.0 * s.MemUsed / s.MemTotal;
        Push(_mem, pct);
        _mem.ValueText = $"{pct:0} %";
        _mem.SubText = $"{Fmt.Bytes(s.MemUsed)} / {Fmt.Bytes(s.MemTotal)}";
        _mem.Model.Text = $"{Fmt.Bytes(s.MemTotal)} {_hw?.RamType}";

        _mem.Tile("Utilisée", Fmt.Bytes(s.MemUsed));
        _mem.Tile("Disponible", Fmt.Bytes(s.MemTotal - s.MemUsed));
        _mem.Tile("Validée", $"{Fmt.Bytes(s.CommitTotal)} / {Fmt.Bytes(s.CommitLimit)}");
        _mem.Tile("En cache", Fmt.Bytes(s.MemCached));
        _mem.Tile("Réserve paginée", Fmt.Bytes(s.PagedPool));
        _mem.Tile("Réserve non paginée", Fmt.Bytes(s.NonPagedPool));
        if (_hw == null) return;
        _mem.Tile("Vitesse", $"{_hw.RamSpeedMTs} MT/s");
        _mem.Line("Type", _hw.RamType);
        _mem.Line("Vitesse", $"{_hw.RamSpeedMTs} MT/s (fréquence réelle {_hw.RamSpeedMTs / 2} MHz)");
        _mem.Line("Emplacements utilisés", $"{_hw.RamSlotsUsed} sur {_hw.RamSlotsTotal}");
        _mem.Line("Format", _hw.RamFormFactor);
        for (int i = 0; i < _hw.RamModules.Count; i++) _mem.Line($"Barrette {i + 1}", _hw.RamModules[i]);
        _mem.Line("Température", "aucune sonde sur ces barrettes");
    }

    /// <summary>Une carte par disque physique, insérées avant le réseau dans l'ordre des numéros.</summary>
    void UpdateDisks(Snapshot s)
    {
        foreach (var a in s.Disks)
        {
            var info = s.Storage.FirstOrDefault(x => x.Number == a.Number);
            if (!_disks.TryGetValue(a.Number, out var m))
            {
                m = _disks[a.Number] = Make($"Disque {a.Number} ({a.Letters})", "DiskBrush", "Temps d'activité (%) sur 60 secondes", 100);
                _metrics.Insert(_metrics.IndexOf(_net), m);
                SelectPending();
            }
            Push(m, a.Active);
            var kind = info == null ? "" : info.IsNvme ? "SSD NVMe" : info.IsSsd ? "SSD" : "Disque dur";
            m.ValueText = $"{a.Active:0} %";
            m.SubText = (kind == "" ? "" : kind + "   ") + $"L {Fmt.Rate(a.Read)}   É {Fmt.Rate(a.Write)}" + (info?.Temp is int t ? $"   {t} °C" : "");
            m.Model.Text = info?.Model ?? "";
            m.Tile("Activité", $"{a.Active:0} %");
            m.Tile("Lecture", Fmt.Rate(a.Read));
            m.Tile("Écriture", Fmt.Rate(a.Write));
            m.Tile("Température", info?.Temp is int tt ? $"{tt} °C" : Sampler.IsAdmin ? "indisponible" : "admin requis");
            if (info != null)
            {
                m.Tile("Santé", info.Health + (info.Life is int l ? $" ({l} %)" : ""));
                m.Line("Modèle", info.Model);
                m.Line("Type", kind);
                m.Line("Interface", info.TransferMode != "" ? info.TransferMode : info.Interface);
                m.Line("Capacité", Fmt.Bytes((long)info.Size));
            }
            foreach (var letter in a.Letters.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var di = new DriveInfo(letter);
                if (di.IsReady) m.Line($"Lecteur {letter}", $"{Fmt.Bytes(di.AvailableFreeSpace)} libres sur {Fmt.Bytes(di.TotalSize)}   {di.VolumeLabel}");
            }
        }
    }
    void UpdateNetwork(Snapshot s)
    {
        Push(_net, s.NetDown + s.NetUp);
        _net.ValueText = Fmt.Rate(s.NetDown + s.NetUp);
        _net.SubText = $"R {Fmt.Rate(s.NetDown)}   E {Fmt.Rate(s.NetUp)}";
        _net.Tile("Réception", Fmt.Rate(s.NetDown));
        _net.Tile("Envoi", Fmt.Rate(s.NetUp));
        // Carte principale : celle qui a une passerelle
        var ni = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
            && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork));
        if (ni == null) return;
        _net.Model.Text = ni.Description;
        _net.Line("Carte", ni.Description);
        _net.Line("Connexion", ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "Ethernet" : ni.NetworkInterfaceType.ToString());
        _net.Line("Vitesse de liaison", ni.Speed >= 1_000_000_000 ? $"{ni.Speed / 1e9:0.#} Gbit/s" : $"{ni.Speed / 1e6:0} Mbit/s");
        _net.Line("Adresse IPv4", string.Join(", ", ni.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address)));
    }

    void UpdateGpu(Snapshot s)
    {
        var first = s.Sensors.FirstOrDefault(x => x.HwType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel);
        if (first == null) { _gpu.ValueText = "-"; _gpu.SubText = "en attente des capteurs"; return; }
        float? G(SensorType t, string n) => s.Find(first.HwType, t, n);
        var load = G(SensorType.Load, "GPU Core") ?? 0;
        var temp = G(SensorType.Temperature, "GPU Core");
        var power = G(SensorType.Power, "GPU Package");
        Push(_gpu, load);
        _gpu.Model.Text = first.Hardware;
        _gpu.ValueText = $"{load:0} %";
        _gpu.SubText = $"{temp:0} °C   {power:0} W";

        _gpu.Tile("Utilisation", $"{load:0} %");
        _gpu.Tile("Fréquence core", Or(G(SensorType.Clock, "GPU Core"), "0", " MHz"));
        _gpu.Tile("Fréquence mémoire", Or(G(SensorType.Clock, "GPU Memory"), "0", " MHz"));
        _gpu.Tile("Température", Or(temp, "0", " °C"));
        _gpu.Tile("Point chaud", Or(G(SensorType.Temperature, "GPU Hot Spot"), "0", " °C"));
        _gpu.Tile("Mémoire (jonction)", Or(G(SensorType.Temperature, "GPU Memory Junction"), "0", " °C"));
        _gpu.Tile("Consommation", Or(power, "0.0", " W"));
        _gpu.Tile("Tension", Or(G(SensorType.Voltage, "GPU Core Voltage"), "0.000", " V"));
        var fans = s.Sensors.Where(x => x.HwType == first.HwType && x.Type == SensorType.Fan).Select(x => $"{x.Value:0}").ToList();
        _gpu.Tile("Ventilateurs", fans.Count > 0 ? string.Join(" / ", fans) + " tr/min" : "-");
        var used = G(SensorType.SmallData, "GPU Memory Used");
        var total = G(SensorType.SmallData, "GPU Memory Total");
        _gpu.Tile("Mémoire dédiée", used is float u && total is float tot ? $"{u / 1024:0.0} / {tot / 1024:0} Go" : "-");
        _gpu.Tile("Contrôleur mémoire", Or(G(SensorType.Load, "GPU Memory Controller"), "0", " %"));
        _gpu.Tile("Moteur vidéo", Or(G(SensorType.Load, "GPU Video Engine"), "0", " %"));
        if (_hw != null) _gpu.Line("Pilote", _hw.GpuDriver);
        if (total is float tt) _gpu.Line("Mémoire dédiée totale", $"{tt / 1024:0} Go");
        if (G(SensorType.Load, "GPU Bus") is float bus) _gpu.Line("Charge du bus PCIe", $"{bus:0} %");
    }
}
