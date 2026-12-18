using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace UsblockAgent;

public class PolicyApplier
{
    private readonly ILogger<PolicyApplier> _log;
    private string _lastApplied = "";

    // Removable Disk class GUID (used by Removable Storage Access policies)
    private const string RemovableDiskGuid = "{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}";
    private const string RemovableStorageRoot = @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices";
    private const string DeviceInstallRestrictions = @"SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Restrictions";

    public PolicyApplier(ILogger<PolicyApplier> log)
    {
        _log = log;
    }

    public bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public string Apply(PolicyPayload policy)
    {
        if (!IsWindows)
        {
            _log.LogWarning("PolicyApplier: no es Windows, se omite aplicación.");
            return "not_windows";
        }

        var signature = $"{policy.mode}|{string.Join(",", policy.allowlist.Select(a => a.device_key).OrderBy(x => x))}";
        if (signature == _lastApplied)
        {
            return "unchanged";
        }

        try
        {
            switch (policy.mode)
            {
                case "block":
                    ApplyBlock();
                    break;
                case "read_only":
                    ApplyReadOnly();
                    break;
                case "allow_all":
                    ApplyAllowAll();
                    break;
                case "allow_whitelist":
                    ApplyAllowWhitelist(policy.allowlist);
                    break;
                default:
                    _log.LogWarning("Modo de política desconocido: {Mode}. Se aplica bloqueo por seguridad.", policy.mode);
                    ApplyBlock();
                    break;
            }

            _lastApplied = signature;
            _log.LogInformation("Política aplicada: {Mode} ({Name})", policy.mode, policy.name);
            return "applied";
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error aplicando política {Mode}", policy.mode);
            return "error";
        }
    }

    private static void SetDword(string path, string name, int value)
    {
        using var key = Registry.LocalMachine.CreateSubKey(path);
        key?.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static int? GetDword(string path, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key?.GetValue(name) as int?;
    }

    private static void SetUsbStorStart(int value)
    {
        // 3 = enabled/manual, 4 = disabled
        SetDword(@"SYSTEM\CurrentControlSet\Services\USBSTOR", "Start", value);
    }

    /// <summary>
    /// Restablece el acceso USB normal al desinstalar el agente: elimina las
    /// claves de directiva creadas por usblock y reactiva USBSTOR.
    /// </summary>
    public static void RestoreUsbAccess()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return;

        try
        {
            SetUsbStorStart(3); // manual = dispositivos USB utilizables

            var removablePath = $@"{RemovableStorageRoot}\{RemovableDiskGuid}";
            using (var key = Registry.LocalMachine.OpenSubKey(removablePath, writable: true))
            {
                if (key != null)
                {
                    foreach (var name in new[] { "Deny_Read", "Deny_Write", "Deny_Execute" })
                        key.DeleteValue(name, throwOnMissingValue: false);
                }
            }

            using (var key = Registry.LocalMachine.OpenSubKey(DeviceInstallRestrictions, writable: true))
            {
                if (key != null)
                {
                    foreach (var name in new[]
                             {
                                 "DenyRemovableDevices", "AllowDeviceIDs",
                                 "DenyDeviceIDs", "DenyDeviceIDsRetroactive"
                             })
                        key.DeleteValue(name, throwOnMissingValue: false);
                }
            }

            foreach (var sub in new[] { "AllowDeviceIDs", "DenyDeviceIDs" })
            {
                using var key = Registry.LocalMachine.OpenSubKey(DeviceInstallRestrictions + @"\" + sub, writable: true);
                if (key == null) continue;
                foreach (var name in key.GetValueNames())
                    key.DeleteValue(name, throwOnMissingValue: false);
            }
        }
        catch
        {
            // La desinstalación no debe fallar si no se puede escribir en el registro.
        }
    }

    private void SetRemovableDiskDeny(bool denyRead, bool denyWrite, bool denyExecute)
    {
        var path = $@"{RemovableStorageRoot}\{RemovableDiskGuid}";
        SetDword(path, "Deny_Read", denyRead ? 1 : 0);
        SetDword(path, "Deny_Write", denyWrite ? 1 : 0);
        SetDword(path, "Deny_Execute", denyExecute ? 1 : 0);
    }

    private void ClearRemovableDiskDeny()
    {
        var path = $@"{RemovableStorageRoot}\{RemovableDiskGuid}";
        DeleteValues(path, "Deny_Read", "Deny_Write", "Deny_Execute");
    }

    private static void DeleteValues(string path, params string[] names)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path, writable: true);
        if (key == null) return;
        if (names.Length == 0) names = key.GetValueNames();
        foreach (var name in names)
            key.DeleteValue(name, throwOnMissingValue: false);
    }

    private void ClearDeviceInstallRestrictions()
    private static void DisableAllRestrictions()
    {
        // Disable all device restrictions, allowing normal USB usage
        SetUsbStorStart(3);

        // Clear RemovableStorageDevices policies
        var removablePath = @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices";
        using (var key = Registry.LocalMachine.OpenSubKey(removablePath, writable: true))
        {
            if (key != null)
            {
                foreach (var name in new[] { "Deny_Read", "Deny_Write", "Deny_Execute" })
                    key.DeleteValue(name, throwOnMissingValue: false);
            }
        }

        // Clear DeviceInstall\Restrictions
        using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Restrictions"))
        {
            if (key != null)
            {
                key.SetValue("DenyRemovableDevices", 0, RegistryValueKind.DWord);
                key.SetValue("AllowDeviceIDs", 0, RegistryValueKind.DWord);
                key.SetValue("DenyDeviceIDs", 0, RegistryValueKind.DWord);
                key.SetValue("DenyDeviceIDsRetroactive", 0, RegistryValueKind.DWord);
            }
        }

        // Clear DeviceInstall\Restrictions\AllowDeviceIDs
        using (var allow = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Restrictions\AllowDeviceIDs"))
        {
            if (allow != null)
            {
                foreach (var name in allow.GetValueNames())
                    allow.DeleteValue(name, false);
            }
        }

        // Clear DeviceInstall\Restrictions\DenyDeviceIDs
        using (var deny = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Restrictions\DenyDeviceIDs"))
        {
            if (deny != null)
            {
                foreach (var name in deny.GetValueNames())
                    deny.DeleteValue(name, false);
            }
        }

        _log.LogInformation("Todas las restricciones de dispositivo desactivadas; se permite el uso normal de USB.");
    }
    {
        DeleteValues(DeviceInstallRestrictions,
            "DenyRemovableDevices", "AllowDeviceIDs", "DenyDeviceIDs", "DenyDeviceIDsRetroactive");
        DeleteValues(DeviceInstallRestrictions + @"\AllowDeviceIDs");
        DeleteValues(DeviceInstallRestrictions + @"\DenyDeviceIDs");
    }

    private void SetDeviceInstallAllowlist(List<AllowlistDevice> allowlist)
    {
        using var key = Registry.LocalMachine.CreateSubKey(DeviceInstallRestrictions);
        if (key == null) return;

        // Deny removable devices by default, allow only listed IDs.
        key.SetValue("DenyRemovableDevices", 1, RegistryValueKind.DWord);
        key.SetValue("AllowDeviceIDs", 1, RegistryValueKind.DWord);
        // Retroactive makes policy apply to already-installed devices too (stricter).
        key.SetValue("DenyDeviceIDsRetroactive", 1, RegistryValueKind.DWord);

        using var allow = Registry.LocalMachine.CreateSubKey(DeviceInstallRestrictions + @"\AllowDeviceIDs");
        if (allow == null) return;

        foreach (var name in allow.GetValueNames())
            allow.DeleteValue(name, false);

        int i = 1;
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in allowlist)
        {
            // Hardware ID (model-level) - allows install for this VID/PID.
            if (!string.IsNullOrWhiteSpace(d.vid) && !string.IsNullOrWhiteSpace(d.pid))
            {
                var hwId = $"USB\\VID_{d.vid}&PID_{d.pid}";
                if (added.Add(hwId))
                    allow.SetValue((i++).ToString(), hwId, RegistryValueKind.String);
            }

            // Specific instance ID when serial is known (stricter/more precise).
            if (d.has_serial && !string.IsNullOrWhiteSpace(d.device_key) &&
                d.device_key.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
            {
                if (added.Add(d.device_key))
                    allow.SetValue((i++).ToString(), d.device_key, RegistryValueKind.String);
            }

            // Also allow USBSTOR-form key when present (some environments match this form).
            if (d.has_serial && !string.IsNullOrWhiteSpace(d.device_key) &&
                d.device_key.StartsWith("USBSTOR\\", StringComparison.OrdinalIgnoreCase))
            {
                // Convert USBSTOR\VID_xxxx&PID_yyyy\SERIAL to a usable instance-style ID if possible
                if (added.Add(d.device_key))
                    allow.SetValue((i++).ToString(), d.device_key, RegistryValueKind.String);
            }
        }

        _log.LogInformation("Allowlist aplicada: {Count} IDs de dispositivo permitidos.", added.Count);
    }

    private void ApplyBlock()
    {
        // Strict block: disable USBSTOR + deny removable devices + deny read/write.
        SetUsbStorStart(4);
        ClearDeviceInstallRestrictions();
        using (var key = Registry.LocalMachine.CreateSubKey(DeviceInstallRestrictions))
        {
            key?.SetValue("DenyRemovableDevices", 1, RegistryValueKind.DWord);
            key?.SetValue("DenyDeviceIDsRetroactive", 1, RegistryValueKind.DWord);
        }
        SetRemovableDiskDeny(denyRead: true, denyWrite: true, denyExecute: true);
    }

    private void ApplyReadOnly()
    {
        // Allow device install/use, but deny writes.
        SetUsbStorStart(3);
        ClearDeviceInstallRestrictions();
        SetRemovableDiskDeny(denyRead: false, denyWrite: true, denyExecute: false);
    }

    private void ApplyAllowAll()
    {
        SetUsbStorStart(3);
        ClearDeviceInstallRestrictions();
        ClearRemovableDiskDeny();
    }

    private void ApplyAllowWhitelist(List<AllowlistDevice> allowlist)
    {
        if (allowlist.Count == 0)
        {
            _log.LogWarning("Política allow_whitelist sin dispositivos autorizados: se aplica bloqueo.");
            ApplyBlock();
            return;
        }

        // Enable service so approved devices can function; restrictions limit which ones.
        SetUsbStorStart(3);
        ClearRemovableDiskDeny(); // do not blanket-block reads/writes for allowed devices
        SetDeviceInstallAllowlist(allowlist);
    }
}
