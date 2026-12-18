using System.Diagnostics;
using System.Text;

Console.OutputEncoding = Encoding.UTF8;
Console.WriteLine("=== usblock Agent - Instalador ===");
Console.WriteLine();

string Default(string prompt, string fallback)
{
    Console.Write($"{prompt} [{fallback}]: ");
    var v = Console.ReadLine();
    return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
}

string? FindMsi(string exeDir, string arch)
{
    var expected = Path.Combine(exeDir, $"UsblockAgent-{arch}.msi");
    if (File.Exists(expected)) return expected;
    return Directory.GetFiles(exeDir, "UsblockAgent-*.msi").OrderByDescending(x => x).FirstOrDefault();
}

void Pause()
{
    Console.WriteLine();
    Console.Write("Presiona Enter para salir...");
    Console.ReadLine();
}

int RunMsiexec(string args)
{
    Console.WriteLine();
    Console.WriteLine("Ejecutando: msiexec " + args);
    Console.WriteLine("(Puede solicitar permisos de administrador)");
    var psi = new ProcessStartInfo
    {
        FileName = "msiexec",
        Arguments = args,
        UseShellExecute = true,
        Verb = "runas"
    };
    var p = Process.Start(psi);
    p?.WaitForExit();
    Console.WriteLine($"msiexec salió con código: {p?.ExitCode}");
    return p?.ExitCode ?? -1;
}

var exeDir = AppContext.BaseDirectory;
var arch = Environment.Is64BitOperatingSystem ? "x64" : "x86";
var msiPath = FindMsi(exeDir, arch);

Console.WriteLine("1) Instalar o actualizar");
Console.WriteLine("2) Desinstalar");
Console.WriteLine("3) Salir");
Console.WriteLine();
Console.Write("Selecciona una opción [1]: ");
var option = (Console.ReadLine() ?? "").Trim();
if (string.IsNullOrWhiteSpace(option)) option = "1";

if (option == "3")
    return;

if (option == "2")
{
    if (msiPath == null)
    {
        Console.WriteLine();
        Console.WriteLine("No se encontró el MSI junto al asistente.");
        Console.WriteLine("Para desinstalar manualmente usa una de estas opciones:");
        Console.WriteLine(" - Inicio > Configuración > Aplicaciones > Usblock Agent > Desinstalar");
        Console.WriteLine(" - o ejecuta: msiexec /x UsblockAgent-x64.msi");
        Pause();
        Environment.Exit(1);
    }

    Console.WriteLine();
    Console.WriteLine($"MSI: {msiPath}");
    Console.Write("¿Desinstalar Usblock Agent? Se restablecerá el acceso USB normal. (s/N): ");
    var confirm = Console.ReadLine();
    if (string.IsNullOrWhiteSpace(confirm) || !confirm.Trim().StartsWith("s", StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine("Cancelado.");
        Pause();
        return;
    }

    RunMsiexec($"/x \"{msiPath}\"");
    Console.WriteLine();
    Console.WriteLine("Nota: también puedes desinstalar desde Inicio > Configuración > Aplicaciones > Usblock Agent.");
    Pause();
    return;
}

if (option != "1")
{
    Console.WriteLine("Opción no válida.");
    Pause();
    Environment.Exit(1);
}

var serverUrl = Default("URL del servidor (SERVER_URL)", "http://localhost:8000");
var enrollToken = Default("Token de enrolamiento (ENROLL_TOKEN)", "change-this-enroll-token");
var heartbeat = Default("Heartbeat segundos (HEARTBEAT_SECONDS)", "60");
if (!int.TryParse(heartbeat, out var hb) || hb <= 0) hb = 60;

if (msiPath == null)
{
    Console.WriteLine();
    Console.WriteLine($"No se encontró el MSI junto al asistente (UsblockAgent-{arch}.msi).");
    Console.WriteLine("Descarga el MSI y el asistente en la misma carpeta, o instala manualmente con:");
    Console.WriteLine($"msiexec /i UsblockAgent-{arch}.msi SERVER_URL=\"{serverUrl}\" ENROLL_TOKEN=\"{enrollToken}\" HEARTBEAT_SECONDS=\"{hb}\"");
    Pause();
    Environment.Exit(1);
}

Console.WriteLine();
Console.WriteLine($"MSI: {msiPath}");
Console.WriteLine($"SERVER_URL={serverUrl}");
Console.WriteLine($"ENROLL_TOKEN={enrollToken}");
Console.WriteLine($"HEARTBEAT_SECONDS={hb}");
Console.WriteLine();
Console.Write("¿Continuar con la instalación? (S/n): ");
var confirmInstall = Console.ReadLine();
if (!string.IsNullOrWhiteSpace(confirmInstall) && confirmInstall.Trim().StartsWith("n", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("Cancelado.");
    Pause();
    return;
}

var msiArgs = $"/i \"{msiPath}\" SERVER_URL=\"{serverUrl}\" ENROLL_TOKEN=\"{enrollToken}\" HEARTBEAT_SECONDS=\"{hb}\"";
RunMsiexec(msiArgs);
Console.WriteLine();
Console.WriteLine("Después de instalar, podrás desinstalar desde:");
Console.WriteLine(" - Inicio > Configuración > Aplicaciones > Usblock Agent");
Console.WriteLine(" - Menú Inicio > Usblock Agent > Desinstalar Usblock Agent");
Pause();
