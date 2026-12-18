using System.ServiceProcess;

namespace UsblockAgent;

/// <summary>
/// Vigilante del servicio del agente: si el servicio se detiene (incluso desde
/// una cuenta con privilegios de administrador), lo vuelve a arrancar.
/// </summary>
public class GuardWorker : BackgroundService
{
    private readonly ILogger<GuardWorker> _log;
    private const string AgentServiceName = "UsblockAgent";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(5);

    public GuardWorker(ILogger<GuardWorker> log)
    {
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.LogInformation("Guard del agente iniciado. Vigilando {Service}", AgentServiceName);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                EnsureService(AgentServiceName);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "No se pudo comprobar/arrancar {Service}", AgentServiceName);
            }
            await Task.Delay(CheckInterval, stoppingToken);
        }
    }

    /// <summary>
    /// Arranca el servicio si no está en ejecución. Se usa tanto desde el guard
    /// como desde la tarea programada de SYSTEM (modo --ensure-once).
    /// </summary>
    public static bool EnsureService(string serviceName)
    {
        try
        {
            using var svc = new ServiceController(serviceName);
            svc.Refresh();
            if (svc.Status == ServiceControllerStatus.Running)
                return true;

            if (svc.Status == ServiceControllerStatus.Stopped)
            {
                svc.Start();
                svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void EnsureAllServices()
    {
        EnsureService(AgentServiceName);
        EnsureService("UsblockAgentGuard");
    }
}
