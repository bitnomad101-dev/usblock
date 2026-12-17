using System;
using System.IO;
using System.Linq;
using WixSharp;
using WixSharp.CommonTasks;
using WixSharp.Forms;

internal class Program
{
    static void Main()
    {
        // Path to published agent files (set by workflow or default relative path)
        var publishDir = Environment.GetEnvironmentVariable("USBLOCK_PUBLISH_DIR");
        if (string.IsNullOrWhiteSpace(publishDir))
        {
            publishDir = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "publish", "win-x64"));
        }

        if (!Directory.Exists(publishDir))
        {
            Console.Error.WriteLine($"Publish directory not found: {publishDir}");
            Console.Error.WriteLine("Set USBLOCK_PUBLISH_DIR or publish the agent first.");
            Environment.Exit(1);
        }

        var project = new ManagedProject("UsblockAgent",
            new InstallDir(@"%ProgramFiles%\UsblockAgent",
                new Files(Path.Combine(publishDir, "*.*")),
                new File(new Id("UsblockAgentExe"), Path.Combine(publishDir, "UsblockAgent.exe"),
                    new ServiceInstaller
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
                    }
                )
            )
        );

        project.GUID = new Guid("7D9A2D0A-5C2A-4D5E-9E7B-1F5D3A9C44B1");
        project.Version = ResolveVersion();
        project.Platform = Platform.x64;
        project.InstallScope = InstallScope.perMachine;
        project.MajorUpgrade = MajorUpgrade.Default;
        project.ControlPanelInfo.Manufacturer = "usblock";
        project.ControlPanelInfo.ProductIcon = null;
        project.ControlPanelInfo.InstallLocation = "[INSTALLDIR]";
        project.OutFileName = "UsblockAgent";

        // Public properties (can be passed via msiexec)
        project.Properties = new[]
        {
            new Property("SERVER_URL", "http://localhost:8000"),
            new Property("ENROLL_TOKEN", "change-this-enroll-token"),
            new Property("HEARTBEAT_SECONDS", "60")
        };

        // Preserve properties across UI/silent modes
        project.DefaultRefAssemblies.Add(typeof(ManagedUI).Assembly.Location);

        // Wizard UI
        project.ManagedUI = new ManagedUI();
        project.ManagedUI.InstallDialogs.Add<WelcomeDialog>()
                                        .Add<InstallDirDialog>()
                                        .Add<ConfigurationDialog>()
                                        .Add<ProgressDialog>()
                                        .Add<ExitDialog>();
        project.ManagedUI.ModifyDialogs.Add<MaintenanceTypeDialog>()
                                       .Add<ProgressDialog>()
                                       .Add<ExitDialog>();

        // Write configuration after files are installed
        project.AfterInstall += Project_AfterInstall;

        // Build MSI
        var msiPath = Compiler.BuildMsi(project);
        Console.WriteLine($"MSI generado: {msiPath}");

        // Also build a setup EXE (managed bootstrapper UI wrapper)
        try
        {
            var exePath = Compiler.BuildManagedSetup(project);
            Console.WriteLine($"Setup EXE generado: {exePath}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"No se pudo generar Setup EXE: {ex.Message}");
            Console.Error.WriteLine("Se generó el MSI; el EXE es opcional.");
        }
    }

    static Version ResolveVersion()
    {
        var v = Environment.GetEnvironmentVariable("USBLOCK_VERSION");
        if (string.IsNullOrWhiteSpace(v)) v = "0.1.0";
        v = v.TrimStart('v', 'V');
        if (Version.TryParse(v, out var parsed)) return parsed;
        // fallback for semver like 0.1.0-beta
        var core = new string(v.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        if (Version.TryParse(core, out parsed)) return parsed;
        return new Version(0, 1, 0);
    }

    static void Project_AfterInstall(SetupEventArgs e)
    {
        if (e.IsUninstalling) return;

        try
        {
            var installDir = e.InstallDir;
            var serverUrl = e.Session.Property("SERVER_URL");
            var enrollToken = e.Session.Property("ENROLL_TOKEN");
            var heartbeat = e.Session.Property("HEARTBEAT_SECONDS");

            if (string.IsNullOrWhiteSpace(serverUrl)) serverUrl = "http://localhost:8000";
            if (string.IsNullOrWhiteSpace(enrollToken)) enrollToken = "change-this-enroll-token";
            if (string.IsNullOrWhiteSpace(heartbeat)) heartbeat = "60";

            // sanitize basic json string values
            serverUrl = EscapeJson(serverUrl.Trim());
            enrollToken = EscapeJson(enrollToken.Trim());
            if (!int.TryParse(heartbeat.Trim(), out var hb) || hb <= 0) hb = 60;

            var configPath = Path.Combine(installDir, "appsettings.json");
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

            File.WriteAllText(configPath, json);

            // Ensure data dir exists
            var dataDir = @"C:\ProgramData\UsblockAgent";
            try { Directory.CreateDirectory(dataDir); } catch { /* best effort */ }
        }
        catch (Exception ex)
        {
            e.Session.Log($"[usblock] Error escribiendo configuración: {ex}");
            // Don't fail install because of config write; service may be configured manually.
        }
    }

    static string EscapeJson(string value)
    {
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
