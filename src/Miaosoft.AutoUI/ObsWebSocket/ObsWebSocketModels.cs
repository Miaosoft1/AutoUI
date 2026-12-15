using System.Text.Json;
using System.Text.Json.Serialization;

namespace Miaosoft.AutoUI.Obs;

[Flags]
public enum ObsEventSubscription
{
    None = 0,
    Scenes = 1 << 2,
    Inputs = 1 << 3,
    Outputs = 1 << 6,
    SceneItems = 1 << 7,
    MediaInputs = 1 << 8
}

public enum ObsAudioMonitorType
{
    None,
    MonitorAndOutput,
    MonitorOnly,
    Unknown
}

public enum ObsMediaInputAction
{
    Play,
    Pause,
    Stop,
    Restart
}

public enum ObsMediaState
{
    None,
    Playing,
    Opening,
    Buffering,
    Paused,
    Stopped,
    Ended,
    Error,
    Unknown
}

public sealed record ObsWebSocketConnectionOptions(
    Uri Endpoint,
    string? Password = null,
    ObsEventSubscription EventSubscriptions = ObsEventSubscription.None,
    TimeSpan? RequestTimeout = null)
{
    public ObsWebSocketConnectionOptions Validate()
    {
        ArgumentNullException.ThrowIfNull(Endpoint);
        if (Endpoint.Scheme is not ("ws" or "wss"))
            throw new ArgumentException("OBS WebSocket endpoint must use ws or wss.", nameof(Endpoint));
        if (!string.IsNullOrWhiteSpace(Endpoint.UserInfo) ||
            !string.IsNullOrWhiteSpace(Endpoint.Query) ||
            !string.IsNullOrWhiteSpace(Endpoint.Fragment))
            throw new ArgumentException(
                "OBS WebSocket endpoint cannot contain user information, query or fragment data.",
                nameof(Endpoint));
        if (Endpoint.Scheme == "ws" && !Endpoint.IsLoopback)
            throw new ArgumentException(
                "Plain ws endpoints are restricted to loopback; remote OBS endpoints must use wss.",
                nameof(Endpoint));
        if (RequestTimeout is { } timeout && timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(RequestTimeout));
        return this;
    }

    public TimeSpan EffectiveRequestTimeout => RequestTimeout ?? TimeSpan.FromSeconds(30);

    public override string ToString() =>
        $"OBS endpoint='{Endpoint.Scheme}://{Endpoint.Host}:{Endpoint.Port}' " +
        $"password-configured={Password?.Length > 0} " +
        $"events={EventSubscriptions}";
}

public sealed record ObsVersion(
    string ApplicationVersion,
    string ObsWebSocketVersion,
    int RpcVersion,
    string Platform,
    string PlatformDescription)
{
    public static ObsVersion FromJson(JsonElement json) => new(
        ReadRequiredString(json, "obsVersion"),
        ReadRequiredString(json, "obsWebSocketVersion"),
        json.GetProperty("rpcVersion").GetInt32(),
        ReadRequiredString(json, "platform"),
        ReadRequiredString(json, "platformDescription"));

    private static string ReadRequiredString(JsonElement json, string name) =>
        json.TryGetProperty(name, out var property)
            ? property.GetString() ?? ""
            : "";
}

public sealed record ObsInput(
    string InputName,
    string InputUuid,
    string InputKind,
    string? UnversionedInputKind = null);

public sealed record ObsScene(
    string SceneName,
    string SceneUuid);

public sealed record ObsSceneItem(
    int SceneItemId,
    string SourceName,
    string SourceUuid,
    string SourceType,
    string InputKind,
    bool SceneItemEnabled,
    JsonElement? SceneItemTransform);

public sealed record ObsInputSettings(
    string InputKind,
    JsonElement InputSettings);

public sealed record ObsSourceActive(
    bool VideoActive,
    bool VideoShowing);

public sealed record ObsCreatedInput(
    string InputUuid,
    int SceneItemId);

// The cursor and duration are null while OBS has not opened a file yet: switching a media source's
// local file resets the source, and a status read in that window returns null for both.
public sealed record ObsMediaStatus(
    ObsMediaState MediaState,
    long? MediaCursor,
    long? MediaDuration);

public sealed record ObsEvent(
    string EventType,
    int EventIntent,
    JsonElement? EventData);

public sealed class ObsRequestException(
    string requestType,
    int statusCode,
    string? comment = null,
    bool actionDispatched = true,
    string? requestId = null,
    JsonElement? responseData = null) : Exception(
        BuildMessage(requestType, statusCode, comment))
{
    public string? RequestId { get; } = requestId;
    public string RequestType { get; } = requestType;
    public int StatusCode { get; } = statusCode;
    public string? Comment { get; } = comment;
    public JsonElement? ResponseData { get; } = responseData?.Clone();
    public bool ActionDispatched { get; } = actionDispatched;

    private static string BuildMessage(string requestType, int code, string? comment) =>
        $"OBS request '{requestType}' failed with code {code}" +
        (string.IsNullOrWhiteSpace(comment) ? "." : $": {comment}");
}

public sealed class ObsOperationUnknownException(
    string requestType,
    string message,
    Exception? inner = null,
    string? requestId = null) : Exception(message, inner)
{
    public string? RequestId { get; } = requestId;
    public string RequestType { get; } = requestType;
    public bool ActionDispatched { get; } = true;
}

public sealed class ObsConnectionException(string message, Exception? inner = null)
    : Exception(message, inner);

internal static class ObsProtocolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static JsonElement Clone(this JsonElement value) =>
        value.Deserialize<JsonElement>(Options);
}
