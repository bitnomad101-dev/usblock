using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace UsblockAgent;

public class ApiClient
{
    private readonly HttpClient _http;
    private readonly AgentConfig _config;
    private readonly ILogger<ApiClient> _log;
    private readonly string _statePath;
    private readonly JsonSerializerOptions _json = new() { PropertyNameCaseInsensitive = true };

    public LocalState State { get; private set; } = new();
    public PolicyPayload? LastPolicy { get; private set; }

    public ApiClient(HttpClient http, AgentConfig config, ILogger<ApiClient> log)
    {
        _http = http;
        _config = config;
        _log = log;
        Directory.CreateDirectory(_config.DataDir);
        _statePath = Path.Combine(_config.DataDir, "state.json");
        LoadState();
        LoadCachedPolicy();
    }

    private void LoadState()
    {
        try
        {
            if (File.Exists(_statePath))
            {
                var json = File.ReadAllText(_statePath);
                State = JsonSerializer.Deserialize<LocalState>(json, _json) ?? new LocalState();
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "No se pudo leer state.json");
        }
    }

    private void SaveState()
    {
        File.WriteAllText(_statePath, JsonSerializer.Serialize(State));
    }

    private string PolicyCachePath => Path.Combine(_config.DataDir, "policy.json");

    private void LoadCachedPolicy()
    {
        try
        {
            if (File.Exists(PolicyCachePath))
            {
                var json = File.ReadAllText(PolicyCachePath);
                LastPolicy = JsonSerializer.Deserialize<PolicyPayload>(json, _json);
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "No se pudo leer policy.json cacheada");
        }
    }

    private void SavePolicyCache(PolicyPayload policy)
    {
        LastPolicy = policy;
        File.WriteAllText(PolicyCachePath, JsonSerializer.Serialize(policy));
    }

    private void SetAuth()
    {
        _http.DefaultRequestHeaders.Authorization = null;
        if (!string.IsNullOrWhiteSpace(State.Token))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", State.Token);
        }
    }

    public async Task<bool> EnsureEnrolledAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(State.Token) && State.AgentId > 0)
            return true;

        var payload = new
        {
            hostname = Environment.MachineName,
            os_version = Environment.OSVersion.VersionString,
            agent_version = "0.1.0",
            enroll_token = _config.EnrollToken
        };

        try
        {
            var res = await _http.PostAsJsonAsync($"{_config.ServerUrl}/api/agent/enroll", payload, ct);
            res.EnsureSuccessStatusCode();
            var body = await res.Content.ReadFromJsonAsync<EnrollResponse>(_json, ct);
            if (body == null || string.IsNullOrWhiteSpace(body.token))
                throw new Exception("Respuesta de enrolamiento inválida");

            State.AgentId = body.agent_id;
            State.Token = body.token;
            SaveState();
            SavePolicyCache(body.policy);
            SetAuth();
            _log.LogInformation("Agente enrolado correctamente. AgentId={AgentId} Policy={Policy}", State.AgentId, body.policy.mode);
            return true;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error al enrolar agente");
            return false;
        }
    }

    public async Task<PolicyPayload?> HeartbeatAsync(CancellationToken ct)
    {
        if (!await EnsureEnrolledAsync(ct)) return LastPolicy;
        SetAuth();
        var payload = new
        {
            hostname = Environment.MachineName,
            os_version = Environment.OSVersion.VersionString,
            agent_version = "0.1.0",
            ip = ""
        };

        try
        {
            var res = await _http.PostAsJsonAsync($"{_config.ServerUrl}/api/agent/heartbeat", payload, ct);
            if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                _log.LogWarning("Token inválido, se forzará re-enrolamiento");
                State = new LocalState();
                SaveState();
                if (!await EnsureEnrolledAsync(ct)) return LastPolicy;
                SetAuth();
                res = await _http.PostAsJsonAsync($"{_config.ServerUrl}/api/agent/heartbeat", payload, ct);
            }
            res.EnsureSuccessStatusCode();
            var body = await res.Content.ReadFromJsonAsync<HeartbeatResponse>(_json, ct);
            if (body?.policy != null)
            {
                SavePolicyCache(body.policy);
                return body.policy;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Heartbeat falló; se usará política cacheada");
        }
        return LastPolicy;
    }

    public async Task SendEventsAsync(IEnumerable<EventIn> events, CancellationToken ct)
    {
        var list = events.ToList();
        if (list.Count == 0) return;
        if (!await EnsureEnrolledAsync(ct)) return;
        SetAuth();

        try
        {
            var res = await _http.PostAsJsonAsync($"{_config.ServerUrl}/api/agent/events", new { events = list }, ct);
            res.EnsureSuccessStatusCode();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "No se pudieron enviar eventos ({Count})", list.Count);
        }
    }
}
