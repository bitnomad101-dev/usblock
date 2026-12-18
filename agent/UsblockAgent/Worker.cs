using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace UsblockAgent;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _log;
    private readonly ApiClient _api;
    private readonly PolicyApplier _applier;
    private readonly AgentConfig _config;
    private readonly HashSet<string> _seenConnected = new(StringComparer.OrdinalIgnoreCase);
    private PolicyPayload? _currentPolicy;

    public Worker(ILogger<Worker> log, ApiClient api, PolicyApplier applier, AgentConfig config)
    {
        _log = log;
        _api = api;
        _applier = applier;
        _config = config;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.LogInformation("Usblock Agent iniciado. Servidor: {Server}", _config.ServerUrl);

        // Initial heartbeat + policy apply
        await DoHeartbeat(stoppingToken);
        await ScanAndReport(stoppingToken, initial: true);

        var nextHeartbeat = DateTime.UtcNow.AddSeconds(_config.HeartbeatSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ScanAndReport(stoppingToken, initial: false);

                if (DateTime.UtcNow >= nextHeartbeat)
                {
                    await DoHeartbeat(stoppingToken);
                    nextHeartbeat = DateTime.UtcNow.AddSeconds(_config.HeartbeatSeconds);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Error en ciclo principal");
            }

            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    private async Task DoHeartbeat(CancellationToken ct)
    {
        var policy = await _api.HeartbeatAsync(ct);
        if (policy != null)
        {
            var previous = _currentPolicy;
            var changed = previous == null || PolicySignature(previous) != PolicySignature(policy);
            _currentPolicy = policy;

            // Si el agente está inactivo, desactivar todas las restricciones para
            // permitir el uso normal de USB en todos los dispositivos.
            if (!policy.is_active)
            {
                _log.LogInformation("Agente inactivo; desactivando todas las restricciones de USB.");
                _applier.DisableAllRestrictions();
                _currentPolicy = null;
                await _api.SendEventsAsync(new[]
                {
                    new EventIn {
                        event_type = "policy_applied",
                        windows_user = Environment.UserName,
                        details = new Dictionary<string, object?> {
                            ["policy_name"] = "Sin política (agente inactivo)",
                            ["policy_mode"] = "inactive",
                            ["result"] = "applied"
                        }
                    }
                }, ct);
            }
            else
            {
                var result = _applier.Apply(policy);
                if (changed || result == "applied")
                {
                    await _api.SendEventsAsync(new[]
                    {
                        new EventIn {
                            event_type = "policy_applied",
                            windows_user = Environment.UserName,
                            details = new Dictionary<string, object?> {
                                ["policy_name"] = policy.name,
                                ["policy_mode"] = policy.mode,
                                ["result"] = result
                            }
                        }
                    }, ct);
                }

                // Cuando cambia la política, re-evaluar dispositivos ya conectados para
                // reportar su estado real bajo la nueva política.
                if (changed)
                {
                    _log.LogInformation("Política cambiada a {Mode}; reescaneando dispositivos.", policy.mode);
                    if (previous != null)
                    {
                        TryRescanDevices();
                        await Task.Delay(TimeSpan.FromSeconds(3), ct);
                    }
                    _seenConnected.Clear();
                    await ScanAndReport(ct, initial: false);
                }
            }
        }
    }

    private void TryRescanDevices()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return;
        try
        {
            var psi = new ProcessStartInfo("pnputil.exe", "/scan-devices")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(15000);
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "No se pudo forzar reescaneo de dispositivos");
        }
    }

    private static string PolicySignature(PolicyPayload p)
        => $"{p.mode}|{string.Join(",", p.allowlist.Select(a => a.device_key).OrderBy(x => x))}";

    private async Task ScanAndReport(CancellationToken ct, bool initial)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            if (initial) _log.LogInformation("No es Windows: omitiendo escaneo de USB (modo desarrollo).");
            return;
        }

        var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var devices = ListUsbStorageDevices();

        foreach (var dev in devices)
        {
            current.Add(dev.device_key);

            if (!_seenConnected.Contains(dev.device_key))
            {
                _seenConnected.Add(dev.device_key);
                var allowed = IsAllowed(dev, _currentPolicy);
                var eventType = allowed ? "connected" : "blocked";

                _log.LogInformation("USB detectado: {Desc} ({Key}) allowed={Allowed}", dev.description, dev.device_key, allowed);

                // If blocked by policy mode, enforcement is already at system level.
                // We still report the event.
                await _api.SendEventsAsync(new[]
                {
                    new EventIn {
                        event_type = eventType,
                        device = dev,
                        windows_user = Environment.UserName,
                        details = new Dictionary<string, object?> {
                            ["policy_mode"] = _currentPolicy?.mode ?? "unknown",
                            ["policy_name"] = _currentPolicy?.name ?? "unknown",
                            ["initial_scan"] = initial
                        }
                    }
                }, ct);
            }
        }

        // Detect removals
        var removed = _seenConnected.Where(k => !current.Contains(k)).ToList();
        foreach (var key in removed)
        {
            _seenConnected.Remove(key);
            await _api.SendEventsAsync(new[]
            {
                new EventIn {
                    event_type = "disconnected",
                    windows_user = Environment.UserName,
                    details = new Dictionary<string, object?> { ["device_key"] = key }
                }
            }, ct);
        }
    }

    private bool IsAllowed(DeviceInfo dev, PolicyPayload? policy)
    {
        if (policy == null) return false; // fail-safe: block
        return policy.mode switch
        {
            "allow_all" => true,
            "block" => false,
            "read_only" => true, // allowed but read-only (enforced by registry)
            "allow_whitelist" => IsInAllowlist(dev, policy),
            _ => false
        };
    }

    private bool IsInAllowlist(DeviceInfo dev, PolicyPayload policy)
    {
        foreach (var a in policy.allowlist)
        {
            // Match by exact device_key
            if (!string.IsNullOrWhiteSpace(a.device_key) &&
                string.Equals(a.device_key, dev.device_key, StringComparison.OrdinalIgnoreCase))
                return true;

            // Match by serial+vid+pid
            if (a.has_serial && dev.has_serial &&
                !string.IsNullOrWhiteSpace(a.serial) && !string.IsNullOrWhiteSpace(dev.serial) &&
                string.Equals(a.serial, dev.serial, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.vid, dev.vid, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.pid, dev.pid, StringComparison.OrdinalIgnoreCase))
                return true;

            // Fallback: VID/PID match only when no serial (less precise)
            if (!a.has_serial && !dev.has_serial &&
                !string.IsNullOrWhiteSpace(a.vid) && !string.IsNullOrWhiteSpace(a.pid) &&
                string.Equals(a.vid, dev.vid, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.pid, dev.pid, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private List<DeviceInfo> ListUsbStorageDevices()
    {
        var list = new List<DeviceInfo>();
        try
        {
            // USBSTOR cubre memorias/discos USB; algunas unidades reportan InterfaceType distinto.
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceID, PNPDeviceID, Caption, Model, Manufacturer, SerialNumber FROM Win32_DiskDrive WHERE InterfaceType='USB' OR PNPDeviceID LIKE 'USBSTOR%'");
            foreach (ManagementObject disk in searcher.Get())
            {
                var pnp = (disk["PNPDeviceID"] as string ?? "").Trim();
                var caption = (disk["Caption"] as string ?? "").Trim();
                var model = (disk["Model"] as string ?? "").Trim();
                var vendor = (disk["Manufacturer"] as string ?? "").Trim();
                var serialFromWmi = (disk["SerialNumber"] as string ?? "").Trim();

                if (string.IsNullOrWhiteSpace(pnp)) continue;

                var parsed = ParsePnpId(pnp);
                var serial = !string.IsNullOrWhiteSpace(parsed.serial) ? parsed.serial : serialFromWmi;
                var hasSerial = !string.IsNullOrWhiteSpace(serial) &&
                                !serial.Contains("&") && // instance IDs with & are not real serials
                                serial.Length >= 5;

                // Build a stable device_key
                var deviceKey = hasSerial
                    ? $"USBSTOR\\VID_{parsed.vid}&PID_{parsed.pid}\\{serial}".ToUpperInvariant()
                    : pnp.ToUpperInvariant();

                list.Add(new DeviceInfo
                {
                    device_key = deviceKey,
                    vid = parsed.vid,
                    pid = parsed.pid,
                    serial = hasSerial ? serial : "",
                    vendor = vendor,
                    model = model,
                    description = !string.IsNullOrWhiteSpace(caption) ? caption : model,
                    device_class = "USBStorage",
                    has_serial = hasSerial
                });
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error enumerando dispositivos USB");
        }
        return list;
    }

    private static (string vid, string pid, string serial) ParsePnpId(string pnp)
    {
        // Examples:
        // USBSTOR\DISK&VEN_SANDISK&PROD_ULTRA&REV_1.00\4C530001234567890123&0
        // USB\VID_0781&PID_5581\4C530001234567890123
        var vid = "";
        var pid = "";
        var serial = "";

        var mVid = Regex.Match(pnp, @"VID_([0-9A-Fa-f]{4})");
        var mPid = Regex.Match(pnp, @"PID_([0-9A-Fa-f]{4})");
        if (mVid.Success) vid = mVid.Groups[1].Value.ToUpperInvariant();
        if (mPid.Success) pid = mPid.Groups[1].Value.ToUpperInvariant();

        // Serial is usually the last segment
        var parts = pnp.Split('\\');
        if (parts.Length >= 3)
        {
            serial = parts[^1].Trim();
            // remove trailing &0 instance suffix common in USBSTOR IDs
            if (serial.EndsWith("&0", StringComparison.OrdinalIgnoreCase))
                serial = serial[..^2];
        }

        // Some devices report non-unique serials; mark as empty if suspicious
        if (serial.Equals("0000000000000000", StringComparison.OrdinalIgnoreCase))
            serial = "";

        return (vid, pid, serial);
    }
}
