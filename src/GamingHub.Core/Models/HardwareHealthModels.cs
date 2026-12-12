using System.Diagnostics;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace GamingHub.Core.Models;

/// <summary>Gesundheitsdaten eines Datenträgers (SMART).</summary>
public sealed class DiskHealthInfo
{
    public string Name { get; set; } = string.Empty;
    public string MediaType { get; set; } = string.Empty;
    public string Health { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public double? TemperatureCelsius { get; set; }
    public int? WearPercent { get; set; }
    public int? PowerOnHours { get; set; }
}

/// <summary>Momentaufnahme der Hardware-Gesundheit.</summary>
public sealed class HardwareHealthSnapshot
{
    public double? CpuTemperatureCelsius { get; set; }
    public double? GpuTemperatureCelsius { get; set; }
    public string CpuTemperatureSource { get; set; } = string.Empty;
    public string GpuTemperatureSource { get; set; } = string.Empty;
    public string SensorStatus { get; set; } = string.Empty;
    public IReadOnlyList<DiskHealthInfo> Disks { get; set; } = Array.Empty<DiskHealthInfo>();
}
