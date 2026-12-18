using System;
using System.Linq;
using WixSharp;

internal class Program
{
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

        var entities = new System.Collections.Generic.List<WixEntity> { service };
        foreach (var f in System.IO.Directory.GetFiles(publishDir).OrderBy(x => x))
        {
            var name = System.IO.Path.GetFileName(f);
            if (string.Equals(name, "UsblockAgent.exe", StringComparison.OrdinalIgnoreCase)) continue;
            entities.Add(new WixSharp.File(f));
        }

        // Lock WiX extension versions to match the WiX tool installed in CI.
        WixExtension.UI.PreferredVersion = "5.0.2";
        WixExtension.Util.PreferredVersion = "5.0.2";

        var project = new ManagedProject("UsblockAgent",
            new Dir(@"%ProgramFiles%\UsblockAgent", entities.ToArray())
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
        project.OutFileName = $"UsblockAgent-{arch}";

        // Public properties (can be passed via msiexec)
        project.Properties = new[]
        {
            new Property("SERVER_URL", "http://localhost:8000") { AttributesDefinition = "Secure=yes" },
            new Property("ENROLL_TOKEN", "change-this-enroll-token") { AttributesDefinition = "Secure=yes" },
            new Property("HEARTBEAT_SECONDS", "60") { AttributesDefinition = "Secure=yes" }
        };

        // Write configuration after files are installed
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

    static void Project_AfterInstall(SetupEventArgs e)
    {
        if (e.IsUninstalling) return;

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
        }
        catch (Exception ex)
        {
            e.Session.Log($"[usblock] Error escribiendo configuración: {ex}");
        }
    }

    static string EscapeJson(string value)
    {
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
