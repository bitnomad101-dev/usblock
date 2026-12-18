using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.Win32;
using WixSharp;

internal class Program
{
    private const string UsbStorPath = @"SYSTEM\CurrentControlSet\Services\USBSTOR";
    private const string RemovableDiskGuid = "{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}";
    private const string RemovableStorageRoot = @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices";
    private const string DeviceInstallRestrictions = @"SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Restrictions";
    private const string WatchdogTaskName = "UsblockAgentWatchdog";

    static void Main()
    {
        var arch = (Environment.GetEnvironmentVariable("USBLOCK_ARCH") ?? "x64").Trim().ToLowerInvariant();
        if (arch != "x64" && arch != "x86")
        {
            Console.Error.WriteLine($"USBLOCK_ARCH inválido: {arch}. Use x64 o x86.");
            Environment.Exit(1);
        }

        var is64 = arch == "x64";
        var platform = is64 ? Platform.x64 : Platform.x86;

        var publishDir = Environment.GetEnvironmentVariable("USBLOCK_PUBLISH_DIR");
        if (string.IsNullOrWhiteSpace(publishDir))
        {
            publishDir = System.IO.Path.GetFullPath(System.IO.Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "publish", $"win-{arch}"));
        }

        if (!System.IO.Directory.Exists(publishDir))
        {
            Console.Error.WriteLine($"Publish directory not found: {publishDir}");
            Console.Error.WriteLine("Set USBLOCK_PUBLISH_DIR or publish the agent first.");
            Environment.Exit(1);
        }

        var serviceExePath = System.IO.Path.Combine(publishDir, "UsblockAgent.exe");
        var guardExePath = System.IO.Path.Combine(publishDir, "UsblockAgentGuard.exe");
        if (!System.IO.File.Exists(guardExePath))
            System.IO.File.Copy(serviceExePath, guardExePath, true);

        var service = new WixSharp.File(serviceExePath);
        service.ServiceInstaller = new ServiceInstaller
        {
            Name = "UsblockAgent",
            DisplayName = "Usblock Agent",
            Description = "Agente de control de dispositivos USB para usblock",
            StartOn = SvcEvent.Install,
            StopOn = SvcEvent.InstallUninstall_Wait,
            RemoveOn = SvcEvent.Uninstall_Wait,
            Start = SvcStartType.auto,
            DelayedAutoStart = false,
            Type = SvcType.ownProcess,
            Account = "LocalSystem",
            Vital = true,
            FirstFailureActionType = FailureActionType.restart,
            SecondFailureActionType = FailureActionType.restart,
            ThirdFailureActionType = FailureActionType.restart,
            RestartServiceDelayInSeconds = 60,
            ResetPeriodInDays = 1
        };

        var guard = new WixSharp.File(guardExePath);
        guard.ServiceInstaller = new ServiceInstaller
        {
            Name = "UsblockAgentGuard",
            DisplayName = "Usblock Agent Guard",
            Description = "Vigilante que impide detener el agente usblock",
            Arguments = "--guard",
            StartOn = SvcEvent.Install,
            StopOn = SvcEvent.InstallUninstall_Wait,
            RemoveOn = SvcEvent.Uninstall_Wait,
            Start = SvcStartType.auto,
            DelayedAutoStart = false,
            Type = SvcType.ownProcess,
            Account = "LocalSystem",
            Vital = true,
            FirstFailureActionType = FailureActionType.restart,
            SecondFailureActionType = FailureActionType.restart,
            ThirdFailureActionType = FailureActionType.restart,
            RestartServiceDelayInSeconds = 60,
            ResetPeriodInDays = 1
        };

        var entities = new List<WixEntity> { service, guard };
        foreach (var f in System.IO.Directory.GetFiles(publishDir).OrderBy(x => x))
        {
            var name = System.IO.Path.GetFileName(f);
            if (string.Equals(name, "UsblockAgent.exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(name, "UsblockAgentGuard.exe", StringComparison.OrdinalIgnoreCase)) continue;
            entities.Add(new WixSharp.File(f));
        }

        // Lock WiX extension versions to match the WiX tool installed in CI.
        WixExtension.UI.PreferredVersion = "5.0.2";
        WixExtension.Util.PreferredVersion = "5.0.2";

        var project = new ManagedProject("Usblock Agent",
            new Dir(@"%ProgramFiles%\UsblockAgent", entities.ToArray()),
            new Dir(@"%ProgramMenu%\Usblock Agent",
                new ExeFileShortcut("Desinstalar Usblock Agent", "[SystemFolder]msiexec.exe", "/x [ProductCode]")
                {
                    WorkingDirectory = "[SystemFolder]",
                    Description = "Desinstala Usblock Agent y restablece el acceso USB"
                }
            )
        );

        project.UpgradeCode = is64
            ? new Guid("D6B2A1E4-9C3F-4A8D-8E21-5F7C9B0D1234")
            : new Guid("9E4C1B7A-3D52-4F86-A2C1-7B8D0E5F3344");
        project.Version = ResolveVersion();
        project.Platform = platform;
        project.Scope = InstallScope.perMachine;
        project.MajorUpgrade = MajorUpgrade.Default;
        project.ControlPanelInfo.Manufacturer = "usblock";
        project.ControlPanelInfo.InstallLocation = "[INSTALLDIR]";
        project.ControlPanelInfo.DisplayName = "Usblock Agent";
        project.ControlPanelInfo.Publisher = "bitnomad101-dev";
        project.ControlPanelInfo.HelpLink = "https://github.com/bitnomad101-dev/usblock";
        project.ControlPanelInfo.Comments = "Agente de control de dispositivos USB para usblock";
        project.ControlPanelInfo.UrlInfoAbout = "https://github.com/bitnomad101-dev/usblock";
        project.OutFileName = $"UsblockAgent-{arch}";

        // Public properties (can be passed via msiexec)
        project.Properties = new[]
        {
            new Property("SERVER_URL", "http://localhost:8000") { AttributesDefinition = "Secure=yes" },
            new Property("ENROLL_TOKEN", "change-this-enroll-token") { AttributesDefinition = "Secure=yes" },
            new Property("HEARTBEAT_SECONDS", "60") { AttributesDefinition = "Secure=yes" }
        };

        // Ensure ARP entry properties are set at cost finalize to guarantee
        // the application appears correctly in "Add or Remove Programs"
        project.Actions.Add(new SetPropertyAction
        {
            Id = new Id("Set_ARPDisplayName"),
            PropName = "ARPDisplayName",
            PropValue = project.ControlPanelInfo.DisplayName,
            Step = Step.CostFinalize
        });
        project.Actions.Add(new SetPropertyAction
        {
            Id = new Id("Set_ARPPublisher"),
            PropName = "ARPPublisherName",
            PropValue = project.ControlPanelInfo.Publisher,
            Step = Step.CostFinalize
        });
        project.Actions.Add(new SetPropertyAction
        {
            Id = new Id("Set_ARPHelpLink"),
            PropName = "ARPHelpLink",
            PropValue = project.ControlPanelInfo.HelpLink,
            Step = Step.CostFinalize
        });
        project.Actions.Add(new SetPropertyAction
        {
            Id = new Id("Set_ARPComments"),
            PropName = "ARPComments",
            PropValue = project.ControlPanelInfo.Comments,
            Step = Step.CostFinalize
        });

        project.BeforeInstall += Project_BeforeInstall;
        project.AfterInstall += Project_AfterInstall;

        var msiPath = Compiler.BuildMsi(project);
        if (string.IsNullOrWhiteSpace(msiPath))
        {
            var expected = System.IO.Path.Combine(Environment.CurrentDirectory, $"{project.OutFileName}.msi");
            if (System.IO.File.Exists(expected)) msiPath = expected;
        }
        if (string.IsNullOrWhiteSpace(msiPath) || !System.IO.File.Exists(msiPath))
        {
            Console.Error.WriteLine("Error: no se generó el archivo MSI.");
            Environment.Exit(1);
        }
        Console.WriteLine($"MSI generado: {msiPath}");
    }

    static Version ResolveVersion()
    {
        var v = Environment.GetEnvironmentVariable("USBLOCK_VERSION");
        if (string.IsNullOrWhiteSpace(v)) v = "0.1.0";
        v = v.TrimStart('v', 'V');
        if (Version.TryParse(v, out var parsed)) return parsed;
        var core = new string(v.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        if (Version.TryParse(core, out parsed)) return parsed;
        return new Version(0, 1, 0);
    }

    static void Project_BeforeInstall(SetupEventArgs e)
    {
        // Se elimina antes de que MSI intente detener los servicios: evita que
        // la tarea SYSTEM los vuelva a arrancar durante la desinstalación.
        if (e.IsUninstalling)
            DeleteWatchdogTask(e);
    }

    static void Project_AfterInstall(SetupEventArgs e)
    {
        if (e.IsUninstalling)
        {
            RestoreUsbAccess();
            return;
        }

        try
        {
            var installDir = e.InstallDir;
            var serverUrl = e.Session["SERVER_URL"];
            var enrollToken = e.Session["ENROLL_TOKEN"];
            var heartbeat = e.Session["HEARTBEAT_SECONDS"];

            if (string.IsNullOrWhiteSpace(serverUrl)) serverUrl = "http://localhost:8000";
            if (string.IsNullOrWhiteSpace(enrollToken)) enrollToken = "change-this-enroll-token";
            if (string.IsNullOrWhiteSpace(heartbeat)) heartbeat = "60";

            serverUrl = EscapeJson(serverUrl.Trim());
            enrollToken = EscapeJson(enrollToken.Trim());
            if (!int.TryParse(heartbeat.Trim(), out var hb) || hb <= 0) hb = 60;

            var configPath = System.IO.Path.Combine(installDir, "appsettings.json");
            var json = "{\n" +
                       "  \"Usblock\": {\n" +
                       $"    \"ServerUrl\": \"{serverUrl}\",\n" +
                       $"    \"EnrollToken\": \"{enrollToken}\",\n" +
                       $"    \"HeartbeatSeconds\": {hb},\n" +
                       "    \"DataDir\": \"C:\\\\ProgramData\\\\UsblockAgent\"\n" +
                       "  },\n" +
                       "  \"Logging\": {\n" +
                       "    \"LogLevel\": {\n" +
                       "      \"Default\": \"Information\",\n" +
                       "      \"Microsoft.Hosting.Lifetime\": \"Information\"\n" +
                       "    }\n" +
                       "  }\n" +
                       "}\n";

            System.IO.File.WriteAllText(configPath, json);

            var dataDir = @"C:\ProgramData\UsblockAgent";
            try { System.IO.Directory.CreateDirectory(dataDir); } catch { /* best effort */ }

            CreateWatchdogTask(e, installDir);
        }
        catch (Exception ex)
        {
            e.Session.Log($"[usblock] Error en configuración posterior a la instalación: {ex}");
        }
    }

    static void CreateWatchdogTask(SetupEventArgs e, string installDir)
    {
        var exe = System.IO.Path.Combine(installDir.TrimEnd('\\'), "UsblockAgentGuard.exe");
        // Outer quotes are for schtasks; inner quotes protect the path with spaces.
        var tr = "\"\\\"" + exe + "\\\" --ensure-once\"";
        var args = $"/Create /TN \"{WatchdogTaskName}\" /TR {tr} /SC MINUTE /MO 1 /RU SYSTEM /RL HIGHEST /F";
        RunProcess(e, "schtasks.exe", args);
    }

    static void DeleteWatchdogTask(SetupEventArgs e)
    {
        RunProcess(e, "schtasks.exe", $"/Delete /TN \"{WatchdogTaskName}\" /F");
    }

    static void RunProcess(SetupEventArgs e, string file, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(15000);
        }
        catch (Exception ex)
        {
            e.Session.Log($"[usblock] No se pudo ejecutar {file}: {ex.Message}");
        }
    }

    static void RestoreUsbAccess()
    {
        try
        {
            // 3 = manual/enabled: los dispositivos USB vuelven a funcionar con normalidad.
            SetDword(UsbStorPath, "Start", 3);

            var removable = $@"{RemovableStorageRoot}\{RemovableDiskGuid}";
            DeleteValues(removable, "Deny_Read", "Deny_Write", "Deny_Execute");
            DeleteValues(DeviceInstallRestrictions,
                "DenyRemovableDevices", "AllowDeviceIDs", "DenyDeviceIDs", "DenyDeviceIDsRetroactive");
            DeleteValues(DeviceInstallRestrictions + @"\AllowDeviceIDs");
            DeleteValues(DeviceInstallRestrictions + @"\DenyDeviceIDs");
        }
        catch
        {
            // La desinstalación no debe fallar si no se puede escribir en el registro.
        }
    }

    static void SetDword(string path, string name, int value)
    {
        using var key = Registry.LocalMachine.CreateSubKey(path);
        key?.SetValue(name, value, RegistryValueKind.DWord);
    }

    static void DeleteValues(string path, params string[] names)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path, writable: true);
        if (key == null) return;
        if (names.Length == 0) names = key.GetValueNames();
        foreach (var name in names)
            key.DeleteValue(name, throwOnMissingValue: false);
    }

    static string EscapeJson(string value)
    {
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
