namespace UsblockAgent;

public class AgentConfig
{
    public string ServerUrl { get; set; } = "http://localhost:8000";
    public string EnrollToken { get; set; } = "change-this-enroll-token";
    public int HeartbeatSeconds { get; set; } = 60;
    public string DataDir { get; set; } = @"C:\ProgramData\UsblockAgent";
}

public class LocalState
{
    public int AgentId { get; set; }
    public string Token { get; set; } = "";
}

public class DeviceInfo
{
    public string device_key { get; set; } = "";
    public string vid { get; set; } = "";
    public string pid { get; set; } = "";
    public string serial { get; set; } = "";
    public string vendor { get; set; } = "";
    public string model { get; set; } = "";
    public string description { get; set; } = "";
    public string device_class { get; set; } = "USBStorage";
    public bool has_serial { get; set; } = true;
}

public class EventIn
{
    public string event_type { get; set; } = "";
    public DeviceInfo? device { get; set; }
    public string windows_user { get; set; } = "";
    public Dictionary<string, object?> details { get; set; } = new();
}

public class PolicyPayload
{
    public int id { get; set; }
    public string name { get; set; } = "";
    public string mode { get; set; } = "block"; // block|read_only|allow_all|allow_whitelist
    public List<AllowlistDevice> allowlist { get; set; } = new();
}

public class AllowlistDevice
{
    public string device_key { get; set; } = "";
    public string vid { get; set; } = "";
    public string pid { get; set; } = "";
    public string serial { get; set; } = "";
    public bool has_serial { get; set; } = true;
}

public class EnrollResponse
{
    public int agent_id { get; set; }
    public string token { get; set; } = "";
    public PolicyPayload policy { get; set; } = new();
}

public class HeartbeatResponse
{
    public bool ok { get; set; }
    public PolicyPayload policy { get; set; } = new();
}

public class PolicyResponse
{
    public PolicyPayload policy { get; set; } = new();
}
