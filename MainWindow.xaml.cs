using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Wpf.Ui.Controls;

namespace Vigie;

public partial class MainWindow : FluentWindow
{
    sealed class Page(string title, SymbolRegular icon, Func<UIElement> create)
    {
        public string Title { get; } = title;
        public SymbolRegular Icon { get; } = icon;
        public Func<UIElement> Create { get; } = create;
        public UIElement? View;
    }

    readonly List<Page> _pages = new()
    {
        new("Processus", SymbolRegular.AppsList24, () => new ProcessesView()),
        new("Performance", SymbolRegular.DataArea24, () => new PerformanceView()),
        new("Overclocking GPU", SymbolRegular.TopSpeed24, () => new GpuView()),
        new("Ventilateurs", SymbolRegular.WeatherSqualls24, () => new FansView()),
        new("Capteurs", SymbolRegular.Temperature24, () => new SensorsView()),
        new("Disques", SymbolRegular.HardDrive20, () => new DisksView()),
        new("Démarrage", SymbolRegular.Rocket24, () => new StartupView()),
    };

    public MainWindow()
    {
        InitializeComponent();
        Sidebar.Resources["NavItemWidth"] = 48.0;
        Sidebar.Resources["NavLabelOpacity"] = 0.0;
        AdminBar.IsOpen = !Sampler.IsAdmin;
        ElevateButton.Visibility = Sampler.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
        foreach (var p in _pages.Where(p => p.Title is "Performance" or "Overclocking GPU")) p.View = p.Create(); // créées d'avance : historique des graphiques, et courbe ventilo GPU active dès le démarrage ; les autres à la demande (les DataGrid mesurés hors écran ont des colonnes de largeur nulle)
        Nav.ItemsSource = _pages;
        Nav.SelectedIndex = 0;
        RunSelfTestIfAsked();
    }

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is Page p) Show(p.View ??= p.Create());
    }

    UIElement? _settings;

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        Nav.SelectedIndex = -1; // aucun onglet surligné
        Show(_settings ??= new SettingsView());
    }

    void Show(UIElement view)
    {
        if (Host.Content == view) return;
        Host.Content = view;
        // Fondu + glissement court à chaque changement d'onglet
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Host.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        ((TranslateTransform)Host.RenderTransform).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }

    static readonly Brush SidebarBack = MakeFrozen(new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x24)));
    static readonly System.Windows.Media.Effects.DropShadowEffect SidebarShadow = MakeFrozen(new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 0, Opacity = 0.5 });
    static T MakeFrozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    // Dépliage au survol, par-dessus le contenu ; court délai pour ignorer un simple passage de souris
    void Sidebar_MouseEnter(object sender, MouseEventArgs e)
    {
        Sidebar.Background = SidebarBack;
        Sidebar.Effect = SidebarShadow;
        Sidebar.BeginAnimation(WidthProperty, new DoubleAnimation(220, TimeSpan.FromMilliseconds(220))
        {
            BeginTime = TimeSpan.FromMilliseconds(120),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    // Pendant le dépliage : tuiles qui s'élargissent, libellés qui apparaissent en fondu
    void Sidebar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        Sidebar.Resources["NavItemWidth"] = Math.Max(48, w - 16);
        Sidebar.Resources["NavLabelOpacity"] = Math.Clamp((w - 90) / 100, 0, 1);
    }

    void Sidebar_MouseLeave(object sender, MouseEventArgs e)
    {
        var a = new DoubleAnimation(64, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        a.Completed += (_, _) =>
        {
            if (Sidebar.IsMouseOver) return;
            Sidebar.Background = Brushes.Transparent;
            Sidebar.Effect = null;
        };
        Sidebar.BeginAnimation(WidthProperty, a);
    }

    void Elevate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--relaunch {Environment.ProcessId}") { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
        }
        catch (System.ComponentModel.Win32Exception) { } // UAC refusé : on reste en mode limité
    }

    /// <summary>Vigie.exe --page Nom --snap fichier.png : capture la fenêtre après 8 s puis quitte (tests).</summary>
    static IEnumerable<DependencyObject> Descendants(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Descendants(c)) yield return x;
        }
    }

    void RunSelfTestIfAsked()
    {
        var args = Environment.GetCommandLineArgs();
        int snap = Array.IndexOf(args, "--snap");
        if (snap < 0 || snap + 1 >= args.Length) return;
        int page = Array.IndexOf(args, "--page");
        if (page >= 0 && page + 1 < args.Length && args[page + 1] == "Réglages") Settings_Click(this, null!);
        else if (page >= 0 && page + 1 < args.Length) Nav.SelectedItem = _pages.FirstOrDefault(p => p.Title == args[page + 1]) ?? _pages[0];
        ((Panel)Content).Background = new SolidColorBrush(Color.FromRgb(32, 32, 32));
        if (args.Contains("--sidebar")) Sidebar_MouseEnter(this, null!);
        int w = Array.IndexOf(args, "--wait"); // délai avant capture, en secondes (défaut 8)
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(w >= 0 && w + 1 < args.Length && int.TryParse(args[w + 1], out var sec) ? sec : 8) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            var root = (FrameworkElement)Content;
            // Défilement déterministe pour les captures : --scroll 600 (défaut : en haut)
            int sc = Array.IndexOf(args, "--scroll");
            double offset = sc >= 0 && sc + 1 < args.Length && double.TryParse(args[sc + 1], out var o) ? o : 0;
            foreach (var sv in Descendants(root).OfType<ScrollViewer>()) sv.ScrollToVerticalOffset(offset);
            root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(args[snap + 1])) enc.Save(f);
            Application.Current.Shutdown();
        };
        t.Start();
    }
}
