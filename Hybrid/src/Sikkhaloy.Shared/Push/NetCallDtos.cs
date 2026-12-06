namespace Sikkhaloy.Shared.Push;

/// <summary>One WebRTC ICE server (STUN or TURN). Same shape as the browser's RTCIceServer.</summary>
public sealed class NetCallIceServerDto
{
    public List<string> Urls { get; set; } = [];
    public string? Username { get; set; }
    public string? Credential { get; set; }
}

public sealed class NetCallStartRequest
{
    public int StudentID { get; set; }
}

/// <summary>
/// নেট কল: the office user's side of a new in-app internet call. CallId + CallerKey authorize the
/// signaling calls (/netcall-api/{id}/...); the JWT never reaches the browser script.
/// </summary>
public sealed class NetCallStartResult
{
    public string? Error { get; set; }
    public string CallId { get; set; } = "";
    public string CallerKey { get; set; } = "";
    public List<NetCallIceServerDto> IceServers { get; set; } = [];
    public bool TurnConfigured { get; set; }
    public int RingSeconds { get; set; } = 45;
    public string StudentName { get; set; } = "";
    public int Devices { get; set; }
}

/// <summary>Which of the asked students have an active app (FCM) device; Enabled = net call is switched on.</summary>
public sealed class NetCallDevicesDto
{
    public bool Enabled { get; set; }
    public List<int> StudentIds { get; set; } = [];
    public string? Error { get; set; }
}
