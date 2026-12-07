using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using LibreHardwareMonitor.Hardware;

namespace Vigie;

public partial class GpuView : UserControl
{
    IGpuOc? _oc;
    bool _writable;
    readonly ObservableCollection<SensorRow> _live = new();
    readonly Dictionary<string, SensorRow> _liveById = new();
    static readonly Brush MarkBrush = new SolidColorBrush(Color.FromRgb(0x76, 0xB9, 0x00));

    public GpuView()
    {
        InitializeComponent();
        Live.ItemsSource = _live;
        Profiles.ItemsSource = AppSettings.Current.GpuProfiles;
        ShowWarning(!AppSettings.Current.OcWarningAccepted);
        App.Sampler.Updated += OnUpdate;

        App.Sampler.Post(() =>
        {
            var oc = GpuOc.Open(out var error);
            (int, int, int)? current = null;
            try { current = oc?.Read(); } catch (Exception ex) { error = $"Lecture des réglages impossible : {ex.Message}"; oc = null; }
            if (oc != null && Sampler.IsAdmin) // NVIDIA et AMD refusent toute écriture sans droits admin
                FanService.Gpu = oc; // ventilateurs réglés depuis l'onglet Ventilateurs
            Dispatcher.InvokeAsync(() => Opened(oc, error, current));
        });
    }

    void ShowWarning(bool show)
    {
        if (Environment.GetCommandLineArgs().Contains("--accept-oc")) show = false; // captures de test, sans enregistrer l'acceptation
        Warning.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Main.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        ApplyButton.IsEnabled = ResetButton.IsEnabled = !show && _writable;
    }

    void AcceptWarning_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.OcWarningAccepted = true;
        AppSettings.Current.Save();
        ShowWarning(false);
    }

    void Opened(IGpuOc? oc, string? error, (int Core, int Mem, int Power)? current)
    {
        _oc = oc;
        if (oc == null || current is not { } c) { Status.Text = error ?? "GPU indisponible."; return; }
        GpuName.Text = oc.Name;
        Setup(CoreSlider, oc.Core, 5);
        Setup(MemSlider, oc.Mem, 5);
        Setup(PowerSlider, oc.Power, 1);
        ShowValues(c.Core, c.Mem, c.Power);
        Status.Text = $"Réglages actuels du pilote : core {c.Core:+0;-0;0} MHz, mémoire {c.Mem:+0;-0;0} MHz, power limit {c.Power} %.";
        if (!Sampler.IsAdmin)
        {
            Status.Text += " Lecture seule : le pilote exige les droits administrateur pour modifier fréquences et power limit (bouton « Relancer en admin »).";
            return;
        }
        _writable = true;
        Controls.IsEnabled = true;
        ShowWarning(!AppSettings.Current.OcWarningAccepted);
    }

    static void Setup(Slider s, OcRange r, int step)
    {
        s.Minimum = r.Min;
        s.Maximum = Math.Max(r.Max, r.Min + 1);
        s.TickFrequency = step;
        s.IsSnapToTickEnabled = true;
        s.Tag = r;
        PlaceMark(s);
    }

    void Slider_SizeChanged(object sender, SizeChangedEventArgs e) => PlaceMark((Slider)sender);

    /// <summary>Trait vert sous la réglette à la valeur recommandée ; un clic y amène la réglette.</summary>
    static void PlaceMark(Slider s)
    {
        if (s.Tag is not OcRange r || s.Parent is not Grid g || g.Children.OfType<Canvas>().FirstOrDefault() is not { } canvas) return;
        canvas.Children.Clear();
        if (s.ActualWidth <= 0 || r.Max <= r.Min) return;
        const double thumb = 20; // le centre du curseur ne parcourt que la largeur moins le curseur
        double x = thumb / 2 + (r.Recommended - r.Min) / (double)(r.Max - r.Min) * (s.ActualWidth - thumb);
        var mark = new Rectangle { Width = 3, Height = 8, Fill = MarkBrush, RadiusX = 1, RadiusY = 1, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = $"Recommandé : {r.Recommended:+0;-0;0}" };
        mark.MouseLeftButtonUp += (_, _) => s.Value = r.Recommended;
        Canvas.SetLeft(mark, x - 1.5);
        canvas.Children.Add(mark);
    }

    void ShowValues(int core, int mem, int power)
    {
        CoreSlider.Value = core;
        MemSlider.Value = mem;
        PowerSlider.Value = power;
        Slider_Changed(null!, null!);
    }

    void OnUpdate(Snapshot s)
    {
        var gpu = s.Sensors.Where(x => x.HwType is HardwareType.GpuNvidia or HardwareType.GpuAmd
            && (x.Type is SensorType.Temperature or SensorType.Clock or SensorType.Power or SensorType.Fan || x.Type == SensorType.Load && x.Name == "GPU Core")).ToList();
        SensorRow.Sync(_live, _liveById, gpu);
    }

    void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (CoreText == null) return;
        CoreText.Text = $"{CoreSlider.Value:+0;-0;0} MHz";
        MemText.Text = $"{MemSlider.Value:+0;-0;0} MHz";
        PowerText.Text = $"{PowerSlider.Value:0} %";
    }

    async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_oc is not { } oc) return;
        int core = (int)CoreSlider.Value, mem = (int)MemSlider.Value, power = (int)PowerSlider.Value;
        if (core > 0 || mem > 0 || power > oc.PowerDefault)
        {
            bool beyond = core > oc.Core.Recommended || mem > oc.Mem.Recommended;
            var ok = await new Wpf.Ui.Controls.MessageBox
            {
                Title = "Appliquer l'overclocking",
                Content = $"Core {core:+0;-0;0} MHz, mémoire {mem:+0;-0;0} MHz, power limit {power} %.\n\n"
                    + (beyond ? "Au-delà du réglage recommandé : risque réel d'instabilité, testez soigneusement.\n\n" : "")
                    + "Un overclocking instable peut provoquer des artefacts ou un plantage du pilote. Les réglages ne survivent pas à un redémarrage du PC.",
                PrimaryButtonText = "Appliquer",
                CloseButtonText = "Annuler",
            }.ShowDialogAsync();
            if (ok != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        }
        RunOnGpu(() => oc.Apply(core, mem, power), "Appliqué");
    }

    void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_oc is not { } oc) return;
        AppSettings.Current.GpuFan.Mode = FanMode.Auto; // « par défaut » inclut les ventilateurs : retour au pilote
        AppSettings.Current.Save();
        RunOnGpu(oc.Reset, "Réinitialisé");
    }

    /// <summary>Exécute une écriture puis relit l'état réel du pilote pour l'afficher.</summary>
    void RunOnGpu(Action write, string verb)
    {
        ApplyButton.IsEnabled = ResetButton.IsEnabled = false;
        App.Sampler.Post(() =>
        {
            string msg;
            (int Core, int Mem, int Power)? now = null;
            try
            {
                write();
                now = _oc!.Read();
                msg = $"{verb} à {DateTime.Now:HH:mm:ss}. Lu dans le pilote : core {now.Value.Core:+0;-0;0} MHz, mémoire {now.Value.Mem:+0;-0;0} MHz, power limit {now.Value.Power} %.";
            }
            catch (Exception ex) { msg = $"Échec : {ex.Message}"; }
            Dispatcher.InvokeAsync(() =>
            {
                Status.Text = msg;
                if (now is { } n) ShowValues(n.Core, n.Mem, n.Power);
                ApplyButton.IsEnabled = ResetButton.IsEnabled = true;
            });
        });
    }

    void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        var name = ProfileName.Text.Trim();
        if (name.Length == 0) { Status.Text = "Donnez un nom au profil."; return; }
        var list = AppSettings.Current.GpuProfiles;
        list.RemoveAll(p => p.Name == name);
        list.Add(new GpuProfile { Name = name, CoreOffsetMHz = (int)CoreSlider.Value, MemOffsetMHz = (int)MemSlider.Value, PowerPercent = PowerSlider.Value });
        AppSettings.Current.Save();
        Profiles.Items.Refresh();
        Profiles.SelectedItem = list[^1];
        Status.Text = $"Profil « {name} » enregistré.";
    }

    void LoadProfile_Click(object sender, RoutedEventArgs e)
    {
        if (Profiles.SelectedItem is not GpuProfile p || _oc is not { } oc) return;
        ShowValues(oc.Core.Clamp(p.CoreOffsetMHz), oc.Mem.Clamp(p.MemOffsetMHz), oc.Power.Clamp((int)Math.Round(p.PowerPercent)));
        Status.Text = $"Profil « {p.Name} » chargé : cliquez sur « Appliquer » pour l'envoyer au GPU.";
    }

    void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (Profiles.SelectedItem is not GpuProfile p) return;
        AppSettings.Current.GpuProfiles.Remove(p);
        AppSettings.Current.Save();
        Profiles.Items.Refresh();
    }
}
