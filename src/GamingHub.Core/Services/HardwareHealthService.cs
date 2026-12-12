using System.Diagnostics;
using System.Text.Json;
using GamingHub.Core.Models;
using LibreHardwareMonitor.Hardware;

namespace GamingHub.Core.Services;

/// <summary>
/// Liest CPU-/GPU-Temperaturen über LibreHardwareMonitor und die
/// Datenträger-Gesundheit (SMART) über die Windows-Storage-Verwaltung.
/// Alle Zugriffe sind defensiv: Fehlende Sensoren oder fehlende Rechte
/// führen nur zu „n. v.“ statt zu einem Absturz.
/// </summary>
public sealed class HardwareHealthService : IDisposable
{
    private readonly object _lock = new();
    private Computer? _computer;
    private bool _computerUnavailable;
    private bool _disksLoading;
    private DateTime _lastDiskRefresh = DateTime.MinValue;
    private List<DiskHealthInfo> _disks = new();

    public HardwareHealthSnapshot Sample()
    {
        lock (_lock)
        {
            double? cpuTemp = null;
            double? gpuTemp = null;
            string cpuSource = string.Empty;
            string gpuSource = string.Empty;
            string status = string.Empty;

            EnsureComputer();
            if (_computer is not null)
            {
                try
                {
                    foreach (var hardware in _computer.Hardware)
                    {
                        hardware.Update();
                        ReadTemperatures(hardware, ref cpuTemp, ref gpuTemp, ref cpuSource, ref gpuSource);

                        foreach (var sub in hardware.SubHardware)
                        {
                            sub.Update();
                            ReadTemperatures(sub, ref cpuTemp, ref gpuTemp, ref cpuSource, ref gpuSource);
                        }
                    }
                }
                catch
                {
                    status = "Sensoren konnten nicht vollständig gelesen werden.";
                }
            }
            else
            {
                status = "Temperatursensoren nicht verfügbar (ggf. als Administrator starten).";
            }

            if (cpuTemp is null && gpuTemp is null && status.Length == 0 &&
                _computerUnavailable)
                status = "Keine Temperatursensoren gefunden.";

            RefreshDisksIfNeeded();

            return new HardwareHealthSnapshot
            {
                CpuTemperatureCelsius = cpuTemp,
                GpuTemperatureCelsius = gpuTemp,
                CpuTemperatureSource = cpuSource,
                GpuTemperatureSource = gpuSource,
                SensorStatus = status,
                Disks = _disks.ToList()
            };
        }
    }

    private void EnsureComputer()
    {
        if (_computer is not null || _computerUnavailable)
            return;

        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsStorageEnabled = true
            };
            _computer.Open();
        }
        catch
        {
            try { _computer?.Close(); } catch { }
            _computer = null;
            _computerUnavailable = true;
        }
    }

    private static void ReadTemperatures(
        IHardware hardware,
        ref double? cpuTemp,
        ref double? gpuTemp,
        ref string cpuSource,
        ref string gpuSource)
    {
        bool isCpu = hardware.HardwareType == HardwareType.Cpu;
        bool isGpu = hardware.HardwareType is HardwareType.GpuNvidia
            or HardwareType.GpuAmd or HardwareType.GpuIntel;

        if (!isCpu && !isGpu)
            return;

        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.SensorType != SensorType.Temperature || sensor.Value is not { } value)
                continue;
            if (value <= 0 || value > 130)
                continue;

            string name = sensor.Name;
            bool preferred = name.Contains("Package", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("Core", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("GPU", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("Tctl", StringComparison.OrdinalIgnoreCase);

            if (isCpu)
            {
                if (cpuTemp is null || preferred)
                {
                    cpuTemp = cpuTemp is null ? value : (preferred ? Math.Max(cpuTemp.Value, value) : cpuTemp);
                    if (preferred || cpuSource.Length == 0)
                        cpuSource = name;
                }
            }
            else
            {
                if (gpuTemp is null || preferred)
                {
                    gpuTemp = gpuTemp is null ? value : (preferred ? Math.Max(gpuTemp.Value, value) : gpuTemp);
                    if (preferred || gpuSource.Length == 0)
                        gpuSource = name;
                }
            }
        }
    }

    private void RefreshDisksIfNeeded()
    {
        if (_disksLoading)
            return;
        if (_disks.Count > 0 && (DateTime.UtcNow - _lastDiskRefresh).TotalMinutes < 5)
            return;

        _disksLoading = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var disks = await ReadDisksAsync().ConfigureAwait(false);
                lock (_lock)
                {
                    if (disks.Count > 0)
                        _disks = disks;
                    _lastDiskRefresh = DateTime.UtcNow;
                }
            }
            catch
            {
                lock (_lock) _lastDiskRefresh = DateTime.UtcNow;
            }
            finally
            {
                lock (_lock) _disksLoading = false;
            }
        });
    }

    private static async Task<List<DiskHealthInfo>> ReadDisksAsync()
    {
        const string script = """
            $ErrorActionPreference = 'SilentlyContinue'
            Get-PhysicalDisk | ForEach-Object {
                $r = $_ | Get-StorageReliabilityCounter
                $temp = $null
                $wear = $null
                $hours = $null
                if ($r) {
                    if ($r.Temperature -gt 0) { $temp = [double]$r.Temperature }
                    if ($r.Wear -ge 0) { $wear = [int]$r.Wear }
                    if ($r.PowerOnHours -ge 0) { $hours = [int]$r.PowerOnHours }
                }
                [pscustomobject]@{
                    name = [string]$_.FriendlyName
                    health = [string]$_.HealthStatus
                    media = [string]$_.MediaType
                    size = [long]$_.Size
                    temp = $temp
                    wear = $wear
                    hours = $hours
                }
            } | ConvertTo-Json -Compress
            """;

        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);

        using var process = Process.Start(psi);
        if (process is null)
            return new List<DiskHealthInfo>();

        string json = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(json))
            return new List<DiskHealthInfo>();

        var result = new List<DiskHealthInfo>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in doc.RootElement.EnumerateArray())
                AddDisk(result, element);
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            AddDisk(result, doc.RootElement);
        }
        return result;
    }

    private static void AddDisk(List<DiskHealthInfo> target, JsonElement element)
    {
        try
        {
            var disk = new DiskHealthInfo
            {
                Name = element.TryGetProperty("name", out var n) ? n.GetString() ?? "Datenträger" : "Datenträger",
                Health = element.TryGetProperty("health", out var h) ? h.GetString() ?? string.Empty : string.Empty,
                MediaType = element.TryGetProperty("media", out var m) ? m.GetString() ?? string.Empty : string.Empty,
                SizeBytes = element.TryGetProperty("size", out var s) && s.TryGetInt64(out long size) ? size : 0
            };

            if (element.TryGetProperty("temp", out var t) && t.ValueKind == JsonValueKind.Number)
                disk.TemperatureCelsius = t.GetDouble();
            if (element.TryGetProperty("wear", out var w) && w.ValueKind == JsonValueKind.Number)
                disk.WearPercent = w.GetInt32();
            if (element.TryGetProperty("hours", out var hours) && hours.ValueKind == JsonValueKind.Number)
                disk.PowerOnHours = hours.GetInt32();

            target.Add(disk);
        }
        catch
        {
            // defekten Eintrag überspringen
        }
    }

    /// <summary>Erzwingt beim nächsten Sample eine neue SMART-Abfrage.</summary>
    public void InvalidateDisks()
    {
        lock (_lock) _lastDiskRefresh = DateTime.MinValue;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _computer?.Close(); } catch { }
            _computer = null;
        }
    }
}
