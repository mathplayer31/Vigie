using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using LibreHardwareMonitor.Hardware;

namespace Vigie;

public partial class GpuView : UserControl
{
    GpuOc? _oc;
    readonly ObservableCollection<SensorRow> _live = new();
    readonly Dictionary<string, SensorRow> _liveById = new();

    public GpuView()
    {
        InitializeComponent();
        Live.ItemsSource = _live;
        Profiles.ItemsSource = AppSettings.Current.GpuProfiles;
        CoreSlider.Minimum = GpuOc.CoreMin; CoreSlider.Maximum = GpuOc.CoreMax;
        MemSlider.Minimum = GpuOc.MemMin; MemSlider.Maximum = GpuOc.MemMax;
        App.Sampler.Updated += OnUpdate;

        App.Sampler.Post(() =>
        {
            var oc = GpuOc.TryOpen(out var error);
            var current = oc?.Read();
            if (oc != null && Sampler.IsAdmin) // NVAPI refuse toute écriture sans droits admin (NVAPI_INVALID_USER_PRIVILEGE)
            {
                FanService.Gpu = oc; // ventilateurs réglés depuis l'onglet Ventilateurs
            }
            Dispatcher.InvokeAsync(() => Opened(oc, error, current));
        });
    }

    void Opened(GpuOc? oc, string? error, (int Core, int Mem, double Power)? current)
    {
        _oc = oc;
        if (oc == null || current is not { } c) { Status.Text = error ?? "GPU indisponible."; return; }
        GpuName.Text = oc.Name;
        PowerSlider.Minimum = oc.PowerMinPct;
        PowerSlider.Maximum = oc.PowerMaxPct;
        ShowValues(c.Core, c.Mem, c.Power);
        Status.Text = $"Réglages actuels du pilote : core {c.Core:+0;-0;0} MHz, mémoire {c.Mem:+0;-0;0} MHz, power limit {c.Power:0} %.";
        if (!Sampler.IsAdmin)
        {
            Status.Text += " Lecture seule : NVIDIA exige les droits administrateur pour modifier fréquences et power limit (bouton « Relancer en admin »).";
            return;
        }
        Controls.IsEnabled = ApplyButton.IsEnabled = ResetButton.IsEnabled = true;
    }

    void ShowValues(int core, int mem, double power)
    {
        CoreSlider.Value = core;
        MemSlider.Value = mem;
        PowerSlider.Value = power;
        Slider_Changed(null!, null!);
    }

    void OnUpdate(Snapshot s)
    {
        var gpu = s.Sensors.Where(x => x.HwType == HardwareType.GpuNvidia && x.Type is SensorType.Temperature or SensorType.Clock or SensorType.Power or SensorType.Fan
            || x.HwType == HardwareType.GpuNvidia && x.Type == SensorType.Load && x.Name == "GPU Core").ToList();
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
        int core = (int)CoreSlider.Value, mem = (int)MemSlider.Value;
        double power = PowerSlider.Value;
        if (core > 0 || mem > 0 || power > oc.PowerDefaultPct)
        {
            var ok = await new Wpf.Ui.Controls.MessageBox
            {
                Title = "Appliquer l'overclocking",
                Content = $"Core {core:+0;-0;0} MHz, mémoire {mem:+0;-0;0} MHz, power limit {power:0} %.\n\nUn overclocking instable peut provoquer des artefacts ou un plantage du pilote. Les réglages ne survivent pas à un redémarrage du PC.",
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

    /// <summary>Exécute une écriture NVAPI puis relit l'état réel du pilote pour l'afficher.</summary>
    void RunOnGpu(Action write, string verb)
    {
        ApplyButton.IsEnabled = ResetButton.IsEnabled = false;
        App.Sampler.Post(() =>
        {
            string msg;
            (int Core, int Mem, double Power)? now = null;
            try
            {
                write();
                now = _oc!.Read();
                msg = $"{verb} à {DateTime.Now:HH:mm:ss}. Lu dans le pilote : core {now.Value.Core:+0;-0;0} MHz, mémoire {now.Value.Mem:+0;-0;0} MHz, power limit {now.Value.Power:0} %.";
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
        if (Profiles.SelectedItem is not GpuProfile p || _oc == null) return;
        ShowValues(GpuOc.ClampCore(p.CoreOffsetMHz), GpuOc.ClampMem(p.MemOffsetMHz), _oc.ClampPower(p.PowerPercent));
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
