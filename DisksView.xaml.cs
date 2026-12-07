using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Vigie;

sealed class DiskCard : Observable
{
    DiskDetail _d = new();
    public DiskDetail D { get => _d; set { _d = value; Raise(""); } }
    public string Title => $"Disque {D.Number}   {D.Letters}";
    public string Model => D.Model;
    public string HealthText => D.Health + (D.Life is int l ? $"   {l} %" : "");
    public string TempText => D.Temp is int t ? $"{t} °C" : "";
    public Brush HealthBrush => DisksView.BrushFor(D.Health);
}

/// <summary>Santé et S.M.A.R.T. de chaque disque, à la manière de CrystalDiskInfo.</summary>
public partial class DisksView : UserControl
{
    readonly ObservableCollection<DiskCard> _cards = new();
    readonly Dictionary<string, TextBlock> _info = new();
    List<SmartRow> _shownSmart = new();
    readonly Dictionary<string, DiskUsage> _usage = new();

    static readonly Brush[] CatBrushes = { B(0x8A, 0x9B, 0xB0), B(0x4C, 0xC2, 0xFF), B(0x76, 0xB9, 0x00), B(0xFF, 0x7A, 0x59), B(0xFF, 0xD5, 0x4F), B(0xB9, 0x87, 0xFF), B(0x4D, 0xD0, 0xE1), B(0xC0, 0xC0, 0xC0) };
    static readonly Brush FreeBrush = B(0x3A, 0x3A, 0x3A), PendingBrush = B(0x55, 0x55, 0x55);

    static Brush B(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
    static readonly Brush Good = B(0x6C, 0xCB, 0x5F), Caution = B(0xFF, 0xD5, 0x4F), Bad = B(0xFF, 0x5A, 0x5A), Unknown = B(0x9E, 0x9E, 0x9E);
    internal static Brush BrushFor(Health h) => h switch { Health.Bon => Good, Health.Prudence => Caution, Health.Mauvais => Bad, _ => Unknown };

    public DisksView()
    {
        InitializeComponent();
        AdminInfo.IsOpen = !Sampler.IsAdmin;
        Waiting.Visibility = Sampler.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
        List.ItemsSource = _cards;
        App.Sampler.Updated += OnUpdate;
        OnUpdate(App.Sampler.Last);
    }

    void OnUpdate(Snapshot s)
    {
        if (s.Storage.Count == 0) return;
        Waiting.Visibility = Visibility.Collapsed;
        foreach (var d in s.Storage.OrderBy(x => x.Letters == "" ? "~" : x.Letters))
        {
            var card = _cards.FirstOrDefault(c => c.D.Number == d.Number);
            if (card == null) _cards.Add(card = new DiskCard());
            card.D = d;
        }
        if (List.SelectedItem == null) List.SelectedIndex = 0;
        else Show((DiskCard)List.SelectedItem);
    }

    void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is DiskCard c) Show(c);
    }

    void Line(string label, string value)
    {
        if (!_info.TryGetValue(label, out var tb))
        {
            int row = Info.RowDefinitions.Count;
            Info.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Style = (Style)FindResource("Label"), FontSize = 13, Margin = new Thickness(0, 3, 0, 3) };
            tb = new TextBlock { Foreground = (Brush)FindResource("TextFillColorPrimaryBrush"), Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(l, row); Grid.SetRow(tb, row); Grid.SetColumn(tb, 1);
            Info.Children.Add(l); Info.Children.Add(tb);
            _info[label] = tb;
        }
        tb.Text = value;
    }

    void Show(DiskCard c)
    {
        var d = c.D;
        Detail.Visibility = Visibility.Visible;
        HealthBox.BorderBrush = HealthText.Foreground = BrushFor(d.Health);
        HealthText.Text = d.Health.ToString();
        LifeText.Text = d.Life is int life ? $"Durée de vie restante : {life} %" : "";
        TempText.Text = d.Temp is int t ? $"{t} °C" : "-";
        TempLimits.Text = d.TempWarn is > 0 || d.TempCrit is > 0 ? $"Alerte {d.TempWarn} °C, critique {d.TempCrit} °C" : "";

        var kind = d.IsNvme ? "SSD NVMe" : d.IsSsd ? "SSD" : "Disque dur";
        Line("Modèle", d.Model);
        Line("Type", kind);
        Line("Micrologiciel", d.Firmware);
        Line("Numéro de série", d.Serial);
        Line("Interface", d.Interface);
        Line("Mode de transfert", d.TransferMode);
        Line("Lettres de lecteur", d.Letters);
        Line("Capacité", $"{Fmt.Bytes((long)d.Size)} ({d.Size / 1_000_000_000.0:0} Go constructeur)");
        Line("Espace libre", Fmt.Bytes((long)d.Free));
        var features = new[] { d.Smart.Count > 0 ? "S.M.A.R.T." : null, d.Trim ? "TRIM" : null, d.IsNvme ? "NVMe" : null, d.WriteCache ? "Cache d'écriture" : null }.Where(x => x != null);
        Line("Fonctionnalités", string.Join(", ", features));
        Line("Lectures totales (hôte)", d.HostReadsGB is ulong r ? $"{r:N0} Go" : "-");
        Line("Écritures totales (hôte)", d.HostWritesGB is ulong w ? $"{w:N0} Go" : "-");
        Line("Heures de fonctionnement", $"{d.PowerOnHours:N0} h ({d.PowerOnHours / 24.0:N0} jours)");
        Line("Nombre d'allumages", $"{d.PowerOnCount:N0}");
        Line("Contrôleur", d.Controller);

        HCur.Text = d.IsNvme ? "" : "Actuelle";
        HWorst.Text = d.IsNvme ? "" : "Pire";
        HThr.Text = d.IsNvme ? "" : "Seuil";
        ShowUsage(d);
        // Ne reconstruit la table que si une valeur a changé, pour garder un défilement fluide
        if (!_shownSmart.SequenceEqual(d.Smart))
        {
            _shownSmart = d.Smart;
            Smart.ItemsSource = d.Smart.Select(x => new { x.Id, x.Name, x.Current, x.Worst, x.Threshold, x.Raw, Brush = BrushFor(x.State) }).ToList();
        }
    }

    /// <summary>Camembert : catégories (analyse en arrière-plan, une fois par session) et espace libre.</summary>
    void ShowUsage(DiskDetail d)
    {
        var roots = d.Letters.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(l => l + "\\").ToList();
        var drives = roots.Select(r => new System.IO.DriveInfo(r)).Where(x => x.IsReady).ToList();
        if (drives.Count == 0) { UsageStatus.Text = "Aucune partition avec une lettre de lecteur sur ce disque."; Pie.Set(Array.Empty<(double, Brush)>(), "", ""); Legend.ItemsSource = null; return; }
        long total = drives.Sum(x => x.TotalSize), free = drives.Sum(x => x.TotalFreeSpace), used = total - free;
        if (!_usage.TryGetValue(d.Letters, out var u)) _usage[d.Letters] = u = DiskUsage.Start(roots);

        var sizes = u.Bytes.ToArray();
        long others = sizes.Skip(1).Sum();
        long pending = 0;
        // Fin d'analyse : le système reçoit le reste (fichiers protégés, liens physiques de WinSxS comptés une seule fois, métadonnées NTFS)
        if (u.Done) sizes[DiskUsage.System] = Math.Max(0, used - others);
        else pending = Math.Max(0, used - sizes.Sum());

        var rows = new List<(string Name, long Bytes, Brush Brush)>();
        for (int i = 0; i < sizes.Length; i++) rows.Add((DiskUsage.Names[i], sizes[i], CatBrushes[i]));
        rows = rows.Where(r => r.Bytes > 0).OrderByDescending(r => r.Bytes).ToList();
        if (pending > 0) rows.Add(("Analyse en cours", pending, PendingBrush));
        rows.Add(("Libre", free, FreeBrush));

        Pie.Set(rows.Select(r => ((double)r.Bytes, r.Brush)).ToList(), $"{100.0 * used / total:0} %", $"{Fmt.Bytes(used)} / {Fmt.Bytes(total)}");
        Legend.ItemsSource = rows.Select(r => new { r.Name, Size = Fmt.Bytes(r.Bytes), Pct = $"{100.0 * r.Bytes / total:0.0} %", r.Brush }).ToList();
        UsageStatus.Text = u.Done
            ? $"Lecteurs {d.Letters} : {Fmt.Bytes(used)} utilisés sur {Fmt.Bytes(total)}. « Système » comprend aussi les fichiers protégés ou illisibles."
            : $"Analyse des fichiers en cours ({Fmt.Bytes(u.Scanned)} parcourus)...";
    }
}