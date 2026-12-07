using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Vigie;

static class Fmt
{
    static readonly string[] Units = { "o", "Ko", "Mo", "Go", "To" };

    public static string Bytes(double b)
    {
        int u = 0;
        while (b >= 1024 && u < Units.Length - 1) { b /= 1024; u++; }
        return u == 0 ? $"{b:0} {Units[u]}" : $"{b:0.0} {Units[u]}";
    }

    public static string Rate(double bytesPerSec) => bytesPerSec < 1 ? "0 o/s" : Bytes(bytesPerSec) + "/s";

    public static string Sensor(LibreHardwareMonitor.Hardware.SensorType type, float? v)
    {
        if (v is not float x) return "-";
        return type switch
        {
            LibreHardwareMonitor.Hardware.SensorType.Temperature => $"{x:0.0} °C",
            LibreHardwareMonitor.Hardware.SensorType.Clock => $"{x:0} MHz",
            LibreHardwareMonitor.Hardware.SensorType.Fan => $"{x:0} tr/min",
            LibreHardwareMonitor.Hardware.SensorType.Load or LibreHardwareMonitor.Hardware.SensorType.Control or LibreHardwareMonitor.Hardware.SensorType.Level => $"{x:0.0} %",
            LibreHardwareMonitor.Hardware.SensorType.Power => $"{x:0.0} W",
            LibreHardwareMonitor.Hardware.SensorType.Voltage => $"{x:0.000} V",
            LibreHardwareMonitor.Hardware.SensorType.Current => $"{x:0.00} A",
            LibreHardwareMonitor.Hardware.SensorType.Data => $"{x:0.0} Go",
            LibreHardwareMonitor.Hardware.SensorType.SmallData => $"{x:0} Mo",
            LibreHardwareMonitor.Hardware.SensorType.Throughput => Rate(x),
            LibreHardwareMonitor.Hardware.SensorType.Frequency => $"{x:0} Hz",
            _ => $"{x:0.##}",
        };
    }
}

sealed class SensorRow : Observable
{
    public required string Id { get; init; }
    public required string Hardware { get; init; }
    public required string Name { get; init; }
    public required LibreHardwareMonitor.Hardware.SensorType Type { get; init; }
    string _v = "", _min = "", _max = "";
    public string Value { get => _v; set => Set(ref _v, value); }
    public string Min { get => _min; set => Set(ref _min, value); }
    public string Max { get => _max; set => Set(ref _max, value); }
    public string TypeText => Type switch
    {
        LibreHardwareMonitor.Hardware.SensorType.Temperature => "Température",
        LibreHardwareMonitor.Hardware.SensorType.Clock => "Fréquence",
        LibreHardwareMonitor.Hardware.SensorType.Fan => "Ventilateur",
        LibreHardwareMonitor.Hardware.SensorType.Load => "Charge",
        LibreHardwareMonitor.Hardware.SensorType.Control => "Commande",
        LibreHardwareMonitor.Hardware.SensorType.Power => "Puissance",
        LibreHardwareMonitor.Hardware.SensorType.Voltage => "Tension",
        LibreHardwareMonitor.Hardware.SensorType.Current => "Courant",
        LibreHardwareMonitor.Hardware.SensorType.Data or LibreHardwareMonitor.Hardware.SensorType.SmallData => "Données",
        LibreHardwareMonitor.Hardware.SensorType.Throughput => "Débit",
        LibreHardwareMonitor.Hardware.SensorType.Level => "Niveau",
        _ => Type.ToString(),
    };

    /// <summary>Met à jour une collection de lignes à partir des capteurs filtrés, sans recréer les lignes existantes.</summary>
    public static void Sync(System.Collections.ObjectModel.ObservableCollection<SensorRow> rows, Dictionary<string, SensorRow> byId, IEnumerable<SensorInfo> sensors)
    {
        foreach (var s in sensors)
        {
            if (!byId.TryGetValue(s.Id, out var r))
            {
                byId[s.Id] = r = new SensorRow { Id = s.Id, Hardware = s.Hardware, Name = s.Name, Type = s.Type };
                rows.Add(r);
            }
            r.Value = Fmt.Sensor(s.Type, s.Value);
            r.Min = Fmt.Sensor(s.Type, s.Min);
            r.Max = Fmt.Sensor(s.Type, s.Max);
        }
    }
}

abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
