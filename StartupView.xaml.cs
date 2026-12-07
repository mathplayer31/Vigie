using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Vigie;

/// <summary>Un programme lancé à l'ouverture de session (clé Run du registre ou dossier Démarrage).</summary>
sealed class StartupItem : Observable
{
    public required string Entry { get; init; }        // nom de la valeur, ou nom du fichier du dossier Démarrage
    public required string Command { get; init; }
    public required string SourceText { get; init; }
    public required RegistryKey Hive { get; init; }
    public string? RunKey { get; init; }                // null : élément du dossier Démarrage
    public string? FilePath { get; init; }               // élément du dossier Démarrage
    public required string ApprovedKey { get; init; }   // sous-clé StartupApproved où Windows note activé / désactivé
    public string? ExePath { get; init; }
    public string Name { get; init; } = "";
    public string Publisher { get; init; } = "";
    public ImageSource? Icon { get; init; }
    /// <summary>Le programme visé n'existe plus (désinstallé ou déplacé) : entrée orpheline.</summary>
    public bool Missing { get; init; }
    public string MissingText => Missing ? "Fichier introuvable : programme désinstallé ou déplacé, cette entrée peut être retirée." : "";
    public Visibility MissingVisibility => Missing ? Visibility.Visible : Visibility.Collapsed;
    public bool CanEdit => Hive == Registry.CurrentUser || Sampler.IsAdmin;
    public string EditHint => CanEdit ? "" : "Élément commun à tous les utilisateurs : droits administrateur requis pour le modifier.";

    bool _enabled;
    public bool IsEnabled { get => _enabled; set { if (Set(ref _enabled, value)) { Raise(nameof(StateText)); Raise(nameof(StateBrush)); } } }
    public string StateText => IsEnabled ? "Activé" : "Désactivé";
    static readonly Brush On = Frozen(new SolidColorBrush(Color.FromRgb(0x6C, 0xCB, 0x5F))), Off = Frozen(new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0x9E)));
    static Brush Frozen(Brush b) { b.Freeze(); return b; }
    public Brush StateBrush => IsEnabled ? On : Off;
}

public partial class StartupView : UserControl
{
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    readonly ObservableCollection<StartupItem> _items = new();
    bool _loading;

    public StartupView()
    {
        InitializeComponent();
        Grid.ItemsSource = _items;
        Load();
    }

    void Load()
    {
        _loading = true;
        _items.Clear();
        var found = new List<StartupItem>();
        void FromRun(RegistryKey hive, string key, string approved, string source)
        {
            using var k = hive.OpenSubKey(key);
            if (k == null) return;
            foreach (var name in k.GetValueNames().Where(n => n != ""))
                if (k.GetValue(name) is string cmd)
                    found.Add(Make(hive, name, cmd, source, approved, runKey: key, file: null, exe: ExeOf(cmd)));
        }
        void FromFolder(RegistryKey hive, string folder, string source)
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.EnumerateFiles(folder).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                found.Add(Make(hive, Path.GetFileName(f), f, source, "StartupFolder", runKey: null, file: f, exe: f));
        }
        FromRun(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", "Registre (utilisateur)");
        FromRun(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", "Registre (tous les utilisateurs)");
        FromRun(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", "Registre 32 bits (tous les utilisateurs)");
        FromFolder(Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Dossier Démarrage (utilisateur)");
        FromFolder(Registry.LocalMachine, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Dossier Démarrage (tous les utilisateurs)");
        foreach (var i in found.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)) _items.Add(i);
        Status.Text = $"{_items.Count} programmes, {_items.Count(i => i.IsEnabled)} activés. Les changements prennent effet à la prochaine ouverture de session.";
        _loading = false;
    }

    static StartupItem Make(RegistryKey hive, string entry, string cmd, string source, string approved, string? runKey, string? file, string? exe)
    {
        string? desc = null, company = null;
        if (exe != null && File.Exists(exe) && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try { var v = FileVersionInfo.GetVersionInfo(exe); desc = v.FileDescription?.Trim(); company = v.CompanyName?.Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var name = !string.IsNullOrEmpty(desc) && desc.Length <= 60 ? desc : file != null ? Path.GetFileNameWithoutExtension(entry) : entry;
        return new StartupItem
        {
            Entry = entry, Command = cmd, SourceText = source, Hive = hive, RunKey = runKey, FilePath = file, ApprovedKey = Approved + approved,
            ExePath = exe, Name = name, Publisher = company ?? "", Icon = AppIcons.Icon(exe != null && File.Exists(exe) ? exe : null, large: true),
            // Les applis du Store (WindowsApps) sont dans un dossier protégé : illisible ne veut pas dire absent
            Missing = exe == null || !File.Exists(exe) && !exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase),
            IsEnabled = ReadEnabled(hive, Approved + approved, entry),
        };
    }

    /// <summary>Windows note l'état dans StartupApproved : premier octet pair = activé, impair = désactivé (absent = activé).</summary>
    internal static bool ReadEnabled(RegistryKey hive, string key, string entry)
    {
        using var k = hive.OpenSubKey(key);
        return k?.GetValue(entry) is not byte[] { Length: > 0 } b || (b[0] & 1) == 0;
    }

    /// <summary>Même format que le Gestionnaire des tâches : 02 = activé, 03 + date de désactivation = désactivé.</summary>
    internal static byte[] ApprovedValue(bool enabled, DateTime now)
    {
        var b = new byte[12];
        b[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BitConverter.GetBytes(now.ToFileTimeUtc()).CopyTo(b, 4);
        return b;
    }

    /// <summary>Chemin de l'exécutable d'une ligne de commande (« "C:\a b\x.exe" --arg » ou « C:\x.exe -arg »).</summary>
    internal static string? ExeOf(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith('"')) { int end = cmd.IndexOf('"', 1); return end > 1 ? cmd[1..end] : null; }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? cmd[..(exe + 4)] : cmd.Split(' ')[0];
    }

    /// <summary>Clic sur le statut : bascule activé / désactivé.</summary>
    async void State_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_loading || (sender as FrameworkElement)?.DataContext is not StartupItem i) return;
        e.Handled = true;
        if (!i.CanEdit) { Status.Text = i.EditHint; return; }
        bool want = !i.IsEnabled;
        i.IsEnabled = want;
        try
        {
            using var k = i.Hive.CreateSubKey(i.ApprovedKey, true);
            k.SetValue(i.Entry, ApprovedValue(want, DateTime.Now), RegistryValueKind.Binary);
            Status.Text = $"« {i.Name} » {(want ? "activé" : "désactivé")} au démarrage.";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            i.IsEnabled = !want;
            await new Wpf.Ui.Controls.MessageBox { Title = "Impossible de modifier", Content = $"{ex.Message}\n{i.EditHint}", CloseButtonText = "OK" }.ShowDialogAsync();
        }
    }

    async void Properties_Click(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is not StartupItem i) return;
        var lines = new List<string>
        {
            $"Statut : {i.StateText}",
            $"Éditeur : {(i.Publisher == "" ? "inconnu" : i.Publisher)}",
            $"Origine : {i.SourceText}",
            i.FilePath != null ? $"Raccourci : {i.FilePath}" : $"Clé : {(i.Hive == Registry.CurrentUser ? "HKCU" : "HKLM")}\\{i.RunKey}, valeur « {i.Entry} »",
            $"Programme : {i.ExePath ?? "inconnu"}",
            $"Commande : {i.Command}",
        };
        if (i.Missing) lines.Add(i.MissingText);
        if (!i.CanEdit) lines.Add(i.EditHint);
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = i.Name,
            Content = new TextBox { Text = string.Join("\n", lines), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, MinWidth = 520 },
            PrimaryButtonText = "Ouvrir l'emplacement",
            CloseButtonText = "Fermer",
            IsPrimaryButtonEnabled = i.ExePath != null && File.Exists(i.ExePath),
        };
        if (await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary) Open_Click(sender, e);
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is StartupItem { ExePath: { } p } && File.Exists(p))
            Process.Start("explorer.exe", $"/select,\"{p}\"");
    }

    async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is not StartupItem i) return;
        if (!i.CanEdit) { Status.Text = i.EditHint; return; }
        var ok = await new Wpf.Ui.Controls.MessageBox
        {
            Title = "Retirer du démarrage",
            Content = $"Retirer « {i.Name} » de la liste de démarrage ?\n\n{(i.FilePath != null ? "Le raccourci part à la Corbeille." : "L'entrée du registre est supprimée définitivement : seul le programme lui-même pourra la recréer.")} Le programme n'est pas désinstallé. Pour un simple arrêt réversible, utilisez plutôt l'interrupteur.",
            PrimaryButtonText = "Retirer",
            CloseButtonText = "Annuler",
        }.ShowDialogAsync();
        if (ok != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        try
        {
            if (i.FilePath != null)
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(i.FilePath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else
            {
                using var k = i.Hive.OpenSubKey(i.RunKey!, true);
                k?.DeleteValue(i.Entry, false);
            }
            using (var a = i.Hive.OpenSubKey(i.ApprovedKey, true)) a?.DeleteValue(i.Entry, false);
            Load();
            Status.Text = $"« {i.Name} » retiré du démarrage.";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            await new Wpf.Ui.Controls.MessageBox { Title = "Impossible de retirer", Content = $"{ex.Message}\n{i.EditHint}", CloseButtonText = "OK" }.ShowDialogAsync();
        }
    }

    void Refresh_Click(object sender, RoutedEventArgs e) => Load();
}
