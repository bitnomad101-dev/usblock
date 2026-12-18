using System.Diagnostics;

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine("=== usblock Agent - Instalador (Wizard) ===");
Console.WriteLine();

string Default(string prompt, string fallback)
{
    Console.Write($"{prompt} [{fallback}]: ");
    var v = Console.ReadLine();
    return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
}

var serverUrl = Default("URL del servidor (SERVER_URL)", "http://localhost:8000");
var enrollToken = Default("Token de enrolamiento (ENROLL_TOKEN)", "change-this-enroll-token");
var heartbeat = Default("Heartbeat segundos (HEARTBEAT_SECONDS)", "60");
if (!int.TryParse(heartbeat, out var hb) || hb <= 0) hb = 60;

var exeDir = AppContext.BaseDirectory;
var arch = Environment.Is64BitOperatingSystem ? "x64" : "x86";
var msiName = $"UsblockAgent-{arch}.msi";
var msiPath = Path.Combine(exeDir, msiName);

if (!File.Exists(msiPath))
{
    // try any msi next to exe
    var any = Directory.GetFiles(exeDir, "UsblockAgent-*.msi").FirstOrDefault();
    if (any != null) msiPath = any;
}

if (!File.Exists(msiPath))
{
    Console.WriteLine();
    Console.WriteLine($"No se encontró el MSI junto al wizard ({msiName}).");
    Console.WriteLine("Puedes instalar manualmente con:");
    Console.WriteLine($"msiexec /i UsblockAgent-{arch}.msi SERVER_URL=\"{serverUrl}\" ENROLL_TOKEN=\"{enrollToken}\" HEARTBEAT_SECONDS=\"{hb}\"");
    Console.WriteLine();
    Console.Write("Presiona Enter para salir...");
    Console.ReadLine();
    Environment.Exit(1);
}

Console.WriteLine();
Console.WriteLine($"MSI: {msiPath}");
Console.WriteLine($"SERVER_URL={serverUrl}");
Console.WriteLine($"ENROLL_TOKEN={enrollToken}");
Console.WriteLine($"HEARTBEAT_SECONDS={hb}");
Console.WriteLine();
Console.Write("Continuar con la instalación? (S/n): ");
var confirm = Console.ReadLine();
if (!string.IsNullOrWhiteSpace(confirm) && confirm.Trim().ToLowerInvariant().StartsWith("n"))
{
    Console.WriteLine("Cancelado.");
    return;
}

var msiArgs = $"/i \"{msiPath}\" SERVER_URL=\"{serverUrl}\" ENROLL_TOKEN=\"{enrollToken}\" HEARTBEAT_SECONDS=\"{hb}\"";
Console.WriteLine();
Console.WriteLine("Ejecutando: msiexec " + msiArgs);
Console.WriteLine("(Puede solicitar permisos de administrador)");

var psi = new ProcessStartInfo
{
    FileName = "msiexec",
    Arguments = msiArgs,
    UseShellExecute = true,
    Verb = "runas" // elevate
};

try
{
    var p = Process.Start(psi);
    p?.WaitForExit();
    Console.WriteLine($"msiexec salió con código: {p?.ExitCode}");
}
catch (Exception ex)
{
    Console.WriteLine("Error al iniciar msiexec: " + ex.Message);
}

Console.WriteLine();
Console.Write("Presiona Enter para salir...");
Console.ReadLine();
