using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Vigie;

/// <summary>Une ligne : une application (groupe de processus du même exécutable) ou l'un de ses processus.</summary>
sealed class ProcRow : Observable
{
    public int Pid { get; init; }
    public bool IsGroup { get; init; }
    public string Name { get; init; } = "";
    public ImageSource? Icon { get; init; }
    /// <summary>Chemin de l'exécutable (null : processus protégé).</summary>
    public string? Path { get; init; }
    public List<ProcRow> Children { get; } = new();
    double _cpu, _io, _net; long _mem; int _prio; bool _expanded; int _count;
    public double Cpu { get => _cpu; set { if (Set(ref _cpu, value)) { Raise(nameof(CpuText)); Raise(nameof(CpuHeat)); } } }
    public long Mem { get => _mem; set { if (Set(ref _mem, value)) { Raise(nameof(MemText)); Raise(nameof(MemHeat)); } } }
    public double Io { get => _io; set { if (Set(ref _io, value)) { Raise(nameof(IoText)); Raise(nameof(IoHeat)); } } }
    public double Net { get => _net; set { if (Set(ref _net, value)) { Raise(nameof(NetText)); Raise(nameof(NetHeat)); } } }

    /// <summary>Mémoire physique totale, pour colorer la colonne Mémoire en proportion.</summary>
    public static long MemTotal = 1;
    // Pleine intensité : tout le CPU, toute la RAM, 100 Mo/s de disque, 100 Mbit/s de réseau
    public Brush CpuHeat => Heat.Of(Cpu / 100);
    public Brush MemHeat => Heat.Of((double)Mem / MemTotal);
    public Brush IoHeat => Heat.Of(Io / 100e6);
    public Brush NetHeat => Heat.Of(Net / 12.5e6);
    /// <summary>-1 pour un groupe de plusieurs processus (priorités différentes possibles).</summary>
    public int BasePriority { get => _prio; set { if (Set(ref _prio, value)) Raise(nameof(PriorityText)); } }
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }
    public int Count { get => _count; set { if (Set(ref _count, value)) { Raise(nameof(DisplayName)); Raise(nameof(PidText)); Raise(nameof(ChevronVisibility)); } } }

    public string DisplayName => IsGroup && Count > 1 ? $"{Name} ({Count})" : Name;
    public string PidText => IsGroup ? Count == 1 ? $"{Children[0].Pid}" : "" : $"{Pid}";
    public Visibility ChevronVisibility => IsGroup && Count > 1 ? Visibility.Visible : Visibility.Hidden;
    public Thickness Indent => IsGroup ? new Thickness(0) : new Thickness(26, 0, 0, 0);
    public string CpuText => $"{Cpu:0.0} %";
    public string MemText => Fmt.Bytes(Mem);
    public string IoText => Fmt.Rate(Io);
    public string NetText => App.Sampler.Processes.NetAvailable ? Fmt.Rate(Net) : "admin requis";
    public string PriorityText => BasePriority < 0 ? "" : ProcessesView.PriorityName(BasePriority);

    /// <summary>Processus réels visés par une action (le groupe entier ou un seul).</summary>
    public IEnumerable<ProcRow> Targets => IsGroup ? Children : new[] { this };
}

/// <summary>Teinte jaune vers orange selon l'utilisation, comme les colonnes du Gestionnaire des tâches.</summary>
static class Heat
{
    static readonly Brush[] Levels = Enumerable.Range(0, 12).Select(i =>
    {
        double t = i / 11.0;
        var b = new SolidColorBrush(Color.FromArgb((byte)(i == 0 ? 0 : 28 + t * 150), 255, (byte)(200 - t * 90), (byte)(60 - t * 60)));
        b.Freeze();
        return (Brush)b;
    }).ToArray();

    /// <summary>Racine carrée : les petites valeurs restent visibles, comme dans Windows.</summary>
    public static Brush Of(double fraction) => fraction <= 0.001 ? Levels[0] : Levels[(int)Math.Round(Math.Sqrt(Math.Min(1, fraction)) * 11)];
}

public partial class ProcessesView : UserControl
{
    TextBlock _cpuHead = null!, _memHead = null!, _diskHead = null!, _netHead = null!;

    /// <summary>En-tête façon Gestionnaire des tâches : total en grand, nom de la colonne dessous.</summary>
    static TextBlock Header(DataGridColumn col, string label)
    {
        var value = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
        col.Header = new StackPanel { Children = { value, new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Right, FontSize = 12 } } };
        return value;
    }

    static readonly (string Name, ProcessPriorityClass Class, int Base)[] Priorities =
    {
        ("Basse", ProcessPriorityClass.Idle, 4),
        ("Inférieure à la normale", ProcessPriorityClass.BelowNormal, 6),
        ("Normale", ProcessPriorityClass.Normal, 8),
        ("Supérieure à la normale", ProcessPriorityClass.AboveNormal, 10),
        ("Haute", ProcessPriorityClass.High, 13),
        // Temps réel volontairement absent : peut figer le système
    };

    internal static string PriorityName(int basePrio) => basePrio switch
    {
        <= 4 => "Basse", <= 6 => "Inférieure", <= 8 => "Normale", <= 10 => "Supérieure", <= 13 => "Haute", _ => "Temps réel",
    };

    /// <summary>Lignes affichées, dans l'ordre (groupes puis leurs processus s'ils sont dépliés).</summary>
    readonly ObservableCollection<ProcRow> _rows = new();
    readonly Dictionary<string, ProcRow> _groups = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<int, (ProcRow Row, string Key)> _byPid = new();
    string _sortBy = nameof(ProcRow.Cpu);
    ListSortDirection _sortDir = ListSortDirection.Descending;
    bool _syncingPriority;

    public ProcessesView()
    {
        InitializeComponent();
        PriorityBox.ItemsSource = Priorities.Select(p => p.Name).ToList();
        Grid.ItemsSource = _rows;
        Grid.Columns[2].SortDirection = ListSortDirection.Descending;
        ReplaceSwitch.IsChecked = TaskManagerSwap.IsReplaced;
        ReplaceSwitch.IsEnabled = Sampler.IsAdmin;
        ReplaceSwitch.ToolTip = Sampler.IsAdmin
            ? "Clic droit sur la barre des tâches et Ctrl+Maj+Échap ouvrent Vigie (copie installée dans %LocalAppData%\\Vigie)."
            : "Droits administrateur requis pour changer ce réglage (bouton « Relancer en admin »).";
        _cpuHead = Header(CpuCol, "Processeur");
        _memHead = Header(MemCol, "Mémoire");
        _diskHead = Header(DiskCol, "Disque");
        _netHead = Header(NetCol, "Réseau");
        App.Sampler.Updated += OnUpdate;
        OnUpdate(App.Sampler.Last);
    }

    void OnUpdate(Snapshot s)
    {
        if (s.Procs.Count == 0) return;
        ProcRow.MemTotal = Math.Max(1, (long)s.MemTotal);
        _cpuHead.Text = $"{s.CpuTotal:0} %";
        _memHead.Text = s.MemTotal == 0 ? "" : $"{100.0 * s.MemUsed / s.MemTotal:0} %";
        _diskHead.Text = $"{s.DiskActive:0} %";
        _netHead.Text = Fmt.Rate(s.NetDown + s.NetUp);
        var seen = new HashSet<int>();
        foreach (var p in s.Procs)
        {
            seen.Add(p.Pid);
            if (!_byPid.TryGetValue(p.Pid, out var e) || e.Row.Name != Clean(p.Name) && e.Row.Name != p.Name)
            {
                if (e.Row != null) Detach(p.Pid);
                var path = p.Pid > 4 ? AppIcons.PathOf(p.Pid) : null;
                var key = path ?? p.Name; // même exécutable = même application
                if (!_groups.TryGetValue(key, out var g))
                    _groups[key] = g = new ProcRow { IsGroup = true, Name = AppIcons.NameOf(p.Name, path), Icon = AppIcons.Icon(path), Path = path };
                var row = new ProcRow { Pid = p.Pid, Name = Clean(p.Name), Icon = g.Icon, Path = path };
                g.Children.Add(row);
                _byPid[p.Pid] = (row, key);
            }
            var r = _byPid[p.Pid].Row;
            r.Cpu = Math.Round(p.Cpu, 1);
            r.Mem = p.Mem;
            r.Io = p.Io;
            r.Net = p.Net;
            r.BasePriority = p.BasePriority;
        }
        foreach (var pid in _byPid.Keys.Where(k => !seen.Contains(k)).ToList()) Detach(pid);

        foreach (var g in _groups.Values)
        {
            g.Count = g.Children.Count;
            g.Cpu = Math.Round(g.Children.Sum(c => c.Cpu), 1);
            g.Mem = g.Children.Sum(c => c.Mem);
            g.Io = g.Children.Sum(c => c.Io);
            g.Net = g.Children.Sum(c => c.Net);
            g.BasePriority = g.Count == 1 ? g.Children[0].BasePriority : -1;
        }
        Rebuild();
        Status.Text = $"{_groups.Count} applications, {_byPid.Count} processus   CPU {s.CpuTotal:0} %   Mémoire {Fmt.Bytes(s.MemUsed)} / {Fmt.Bytes(s.MemTotal)}";
    }

    static string Clean(string exe) => exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;

    void Detach(int pid)
    {
        var (row, key) = _byPid[pid];
        _byPid.Remove(pid);
        if (!_groups.TryGetValue(key, out var g)) return;
        g.Children.Remove(row);
        if (g.Children.Count == 0) _groups.Remove(key);
    }

    IEnumerable<ProcRow> Sorted(IEnumerable<ProcRow> rows)
    {
        Func<ProcRow, object> k = _sortBy switch
        {
            nameof(ProcRow.Name) => r => r.DisplayName.ToLowerInvariant(),
            nameof(ProcRow.Pid) => r => r.IsGroup && r.Count > 1 ? int.MaxValue : r.IsGroup ? r.Children[0].Pid : r.Pid,
            nameof(ProcRow.Mem) => r => r.Mem,
            nameof(ProcRow.Io) => r => r.Io,
            nameof(ProcRow.Net) => r => r.Net,
            nameof(ProcRow.BasePriority) => r => r.BasePriority,
            _ => r => r.Cpu,
        };
        return _sortDir == ListSortDirection.Ascending ? rows.OrderBy(k) : rows.OrderByDescending(k);
    }

    bool Matches(ProcRow g)
    {
        var q = Search.Text.Trim();
        return q.Length == 0 || g.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || g.Children.Any(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Pid.ToString() == q);
    }

    /// <summary>Remet les lignes dans l'ordre voulu par déplacements minimaux : la sélection et le défilement sont conservés.</summary>
    void Rebuild()
    {
        var want = new List<ProcRow>();
        foreach (var g in Sorted(_groups.Values.Where(Matches)))
        {
            want.Add(g);
            if (g.IsExpanded && g.Count > 1) want.AddRange(Sorted(g.Children));
        }
        for (int i = 0; i < want.Count; i++)
        {
            if (i < _rows.Count && ReferenceEquals(_rows[i], want[i])) continue;
            int j = _rows.IndexOf(want[i]);
            if (j >= 0) _rows.Move(j, i); else _rows.Insert(i, want[i]);
        }
        while (_rows.Count > want.Count) _rows.RemoveAt(_rows.Count - 1);
    }

    void Search_TextChanged(object sender, TextChangedEventArgs e) => Rebuild();

    void Expand_Click(object sender, RoutedEventArgs e) => Rebuild();

    // Colonnes numériques : tri décroissant au premier clic, comme on s'y attend pour trouver les gros consommateurs
    void Grid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var member = e.Column.SortMemberPath;
        bool text = member is "Name";
        var dir = e.Column.SortDirection switch
        {
            null => text ? ListSortDirection.Ascending : ListSortDirection.Descending,
            ListSortDirection.Ascending => ListSortDirection.Descending,
            _ => ListSortDirection.Ascending,
        };
        foreach (var c in Grid.Columns) c.SortDirection = null;
        e.Column.SortDirection = dir;
        (_sortBy, _sortDir) = (member, dir);
        Rebuild();
    }

    ProcRow? Selected => Grid.SelectedItem as ProcRow;

    void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { Path: { } p } && System.IO.File.Exists(p)) Process.Start("explorer.exe", $"/select,\"{p}\"");
    }

    async void Properties_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } r) return;
        var targets = r.Targets.ToList();
        var lines = new List<string>();
        if (r.Path != null)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(r.Path);
                if (!string.IsNullOrWhiteSpace(v.FileDescription)) lines.Add($"Description : {v.FileDescription.Trim()}");
                if (!string.IsNullOrWhiteSpace(v.CompanyName)) lines.Add($"Éditeur : {v.CompanyName.Trim()}");
                if (!string.IsNullOrWhiteSpace(v.ProductVersion)) lines.Add($"Version : {v.ProductVersion.Trim()}");
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        }
        lines.Add($"Emplacement : {r.Path ?? "inaccessible (processus protégé ou droits administrateur requis)"}");
        lines.Add(targets.Count > 1 ? $"Processus : {targets.Count} (PID {string.Join(", ", targets.Take(20).Select(t => t.Pid))}{(targets.Count > 20 ? "..." : "")})" : $"PID : {targets[0].Pid}");
        lines.Add($"Processeur : {r.CpuText}   Mémoire : {r.MemText}   Disque : {r.IoText}   Réseau : {r.NetText}");
        if (r.PriorityText != "") lines.Add($"Priorité : {r.PriorityText}");
        var starts = targets.Select(t => { try { using var p = Process.GetProcessById(t.Pid); return (DateTime?)p.StartTime; } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException) { return null; } })
            .Where(d => d != null).ToList();
        if (starts.Count > 0) lines.Add($"Démarré le : {starts.Min():dd/MM/yyyy HH:mm:ss}");
        // Ligne de commande : celle du processus sélectionné, ou du premier du groupe
        try
        {
            using var q = new System.Management.ManagementObjectSearcher($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {targets[0].Pid}");
            if (q.Get().Cast<System.Management.ManagementBaseObject>().FirstOrDefault()?["CommandLine"] is string cmd && cmd.Length > 0)
                lines.Add($"Ligne de commande{(targets.Count > 1 ? " (premier processus)" : "")} : {cmd}");
        }
        catch (System.Management.ManagementException) { }

        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = r.Name,
            Content = new TextBox { Text = string.Join("\n", lines), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, MinWidth = 560, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "Ouvrir l'emplacement",
            CloseButtonText = "Fermer",
            IsPrimaryButtonEnabled = r.Path != null && System.IO.File.Exists(r.Path),
        };
        if (await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary) OpenLocation_Click(sender, e);
    }

    // Touche Suppr : fin de tâche (avec confirmation), le gros bouton ayant disparu
    void Grid_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Delete) { e.Handled = true; EndTask_Click(sender, e); }
    }

    void OpenWindowsTaskManager_Click(object sender, RoutedEventArgs e) => TaskManagerSwap.OpenReal();

    async void Replace_Click(object sender, RoutedEventArgs e)
    {
        bool on = ReplaceSwitch.IsChecked == true;
        try { TaskManagerSwap.Set(on); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            ReplaceSwitch.IsChecked = !on;
            await new Wpf.Ui.Controls.MessageBox { Title = "Impossible de modifier", Content = ex.Message, CloseButtonText = "OK" }.ShowDialogAsync();
            return;
        }
        if (on)
            await new Wpf.Ui.Controls.MessageBox
            {
                Title = "Vigie remplace le Gestionnaire des tâches",
                Content = $"Clic droit sur la barre des tâches > Gestionnaire des tâches, et Ctrl+Maj+Échap, ouvrent maintenant la copie de Vigie installée ici :\n{TaskManagerSwap.Installed}\n\nVous pouvez déplacer ou supprimer l'exe d'origine. Lancer une version plus récente de Vigie met cette copie à jour. Le bouton « Gestionnaire Windows » ouvre toujours l'original.",
                CloseButtonText = "OK",
            }.ShowDialogAsync();
    }

    void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _syncingPriority = true;
        PriorityBox.SelectedIndex = Selected is { BasePriority: >= 0 } r ? Array.FindLastIndex(Priorities, p => p.Base <= r.BasePriority) : -1;
        _syncingPriority = false;
    }

    async void EndTask_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } r) return;
        var targets = r.Targets.ToList();
        var what = targets.Count > 1 ? $"{r.Name} ({targets.Count} processus)" : $"{r.Name} (PID {targets[0].Pid})";
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Fin de tâche",
            Content = $"Terminer {what} ? Les données non enregistrées de ce programme seront perdues.",
            PrimaryButtonText = "Terminer",
            CloseButtonText = "Annuler",
        };
        if (await box.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        await Run(() => { foreach (var t in targets) { using var p = Process.GetProcessById(t.Pid); p.Kill(); } }, $"Impossible de terminer {r.Name}");
    }

    async void Priority_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPriority || Selected is not { } r || PriorityBox.SelectedIndex < 0) return;
        var prio = Priorities[PriorityBox.SelectedIndex];
        await Run(() => { foreach (var t in r.Targets) { using var p = Process.GetProcessById(t.Pid); p.PriorityClass = prio.Class; } }, $"Impossible de changer la priorité de {r.Name}");
    }

    static async Task Run(Action action, string error)
    {
        try { action(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
        {
            var hint = Sampler.IsAdmin ? "" : "\nCe processus nécessite peut-être les droits administrateur.";
            await new Wpf.Ui.Controls.MessageBox { Title = "Erreur", Content = $"{error} : {ex.Message}{hint}", CloseButtonText = "OK" }.ShowDialogAsync();
        }
    }
}
