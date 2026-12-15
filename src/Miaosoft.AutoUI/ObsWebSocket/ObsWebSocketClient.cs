using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Miaosoft.AutoUI.Obs;

public sealed record ObsWebSocketDiagnostic(
    string RequestId,
    string RequestType,
    JsonElement? RequestData,
    JsonElement? ResponseData,
    bool Succeeded,
    AutoUIDispatchState DispatchState,
    int? StatusCode,
    string? StatusComment,
    string? ExceptionType,
    string? ExceptionMessage,
    TimeSpan Elapsed)
{
    public bool ActionDispatched => DispatchState is not AutoUIDispatchState.NotDispatched;
}

public sealed class ObsWebSocketClient : IAsyncDisposable
{
    private readonly ObsWebSocketConnectionOptions _options;
    private readonly Func<ObsEvent, CancellationToken, Task>? _eventHandler;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ObsWebSocketResponse>> _pending =
        new(StringComparer.Ordinal);
    private Channel<ObsEvent> _events = Channel.CreateUnbounded<ObsEvent>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _shutdown;
    private Task? _receiveLoop;
    private Task? _eventLoop;
    private TaskCompletionSource<bool>? _identified;
    private bool _connected;
    private bool _disposed;

    public ObsWebSocketClient(
        ObsWebSocketConnectionOptions options,
        Func<ObsEvent, CancellationToken, Task>? eventHandler = null)
    {
        _options = options.Validate();
        _eventHandler = eventHandler;
    }

    public bool IsConnected => _connected &&
        _socket?.State == WebSocketState.Open;

    public event Action<ObsWebSocketDiagnostic>? OperationCompleted;

    public async Task ConnectAsync(CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsConnected) return;

        await _connectGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (IsConnected) return;
            await ResetConnectionAsync().ConfigureAwait(false);

            var socket = new ClientWebSocket();
            var shutdown = new CancellationTokenSource();
            var identified = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _socket = socket;
            _shutdown = shutdown;
            _identified = identified;

            try
            {
                await socket.ConnectAsync(_options.Endpoint, cancellation).ConfigureAwait(false);
                _receiveLoop = ReceiveLoopAsync(socket, shutdown.Token);
                _eventLoop = _eventHandler is null
                    ? Task.CompletedTask
                    : EventLoopAsync(shutdown.Token);

                using var timeout = new CancellationTokenSource(
                    _options.EffectiveRequestTimeout, TimeProvider.System);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellation, timeout.Token);
                try
                {
                    await identified.Task.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException error) when (
                    timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
                {
                    throw new ObsConnectionException(
                        "OBS WebSocket identification did not complete before the timeout.", error);
                }
                _connected = true;
            }
            catch (OperationCanceledException)
            {
                await AbortConnectionAsync().ConfigureAwait(false);
                throw;
            }
            catch (ObsConnectionException)
            {
                await AbortConnectionAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception error)
            {
                await AbortConnectionAsync().ConfigureAwait(false);
                throw new ObsConnectionException(
                    $"Could not connect to OBS WebSocket endpoint '{_options.Endpoint}'.",
                    error);
            }
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public async Task<ObsVersion> GetVersionAsync(
        CancellationToken cancellation = default) =>
        ObsVersion.FromJson(await RequestAsync("GetVersion", cancellation: cancellation)
            .ConfigureAwait(false));

    public async Task<IReadOnlyList<ObsInput>> GetInputListAsync(
        CancellationToken cancellation = default)
    {
        var response = await RequestAsync("GetInputList", cancellation: cancellation)
            .ConfigureAwait(false);
        return ReadArray<ObsInput>(response, "inputs");
    }

    public async Task<ObsInputSettings> GetInputSettingsAsync(
        string inputName, CancellationToken cancellation = default)
    {
        var response = await RequestAsync("GetInputSettings",
            new { inputName }, cancellation).ConfigureAwait(false);
        return new(
            response.GetProperty("inputKind").GetString() ?? "",
            response.GetProperty("inputSettings").Clone());
    }

    public Task SetInputSettingsAsync(
        string inputName,
        object inputSettings,
        bool overlay = true,
        CancellationToken cancellation = default) =>
        RequestCompletedAsync(
            "SetInputSettings",
            new { inputName, inputSettings, overlay },
            cancellation);

    public async Task<ObsCreatedInput> CreateInputAsync(
        string sceneName,
        string inputName,
        object inputSettings,
        bool sceneItemEnabled = false,
        string inputKind = "ffmpeg_source",
        CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "CreateInput",
            new
            {
                sceneName,
                inputName,
                inputKind,
                inputSettings,
                sceneItemEnabled
            },
            cancellation).ConfigureAwait(false);
        return new(
            response.GetProperty("inputUuid").GetString() ?? "",
            response.GetProperty("sceneItemId").GetInt32());
    }

    public Task RemoveInputAsync(
        string inputName, CancellationToken cancellation = default) =>
        RequestCompletedAsync(
            "RemoveInput", new { inputName }, cancellation);

    public async Task<ObsSourceActive> GetSourceActiveAsync(
        string sourceName, CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "GetSourceActive", new { sourceName }, cancellation).ConfigureAwait(false);
        return new(
            response.GetProperty("videoActive").GetBoolean(),
            response.GetProperty("videoShowing").GetBoolean());
    }

    public async Task<IReadOnlyList<ObsScene>> GetSceneListAsync(
        CancellationToken cancellation = default)
    {
        var response = await RequestAsync("GetSceneList", cancellation: cancellation)
            .ConfigureAwait(false);
        return ReadArray<ObsScene>(response, "scenes");
    }

    public async Task<string> GetCurrentProgramSceneAsync(
        CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "GetCurrentProgramScene", cancellation: cancellation).ConfigureAwait(false);
        return response.GetProperty("currentProgramSceneName").GetString() ?? "";
    }

    public async Task<IReadOnlyList<ObsSceneItem>> GetSceneItemListAsync(
        string sceneName, CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "GetSceneItemList", new { sceneName }, cancellation).ConfigureAwait(false);
        return ReadArray<ObsSceneItem>(response, "sceneItems");
    }

    public async Task<int> CreateSceneItemAsync(
        string sceneName,
        string sourceName,
        bool sceneItemEnabled = false,
        CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "CreateSceneItem",
            new { sceneName, sourceName, sceneItemEnabled },
            cancellation).ConfigureAwait(false);
        return response.GetProperty("sceneItemId").GetInt32();
    }

    public Task RemoveSceneItemAsync(
        string sceneName,
        int sceneItemId,
        CancellationToken cancellation = default) =>
        RequestCompletedAsync(
            "RemoveSceneItem", new { sceneName, sceneItemId }, cancellation);

    public async Task<bool> GetSceneItemEnabledAsync(
        string sceneName,
        int sceneItemId,
        CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "GetSceneItemEnabled", new { sceneName, sceneItemId }, cancellation)
            .ConfigureAwait(false);
        return response.GetProperty("sceneItemEnabled").GetBoolean();
    }

    public Task SetSceneItemEnabledAsync(
        string sceneName,
        int sceneItemId,
        bool sceneItemEnabled,
        CancellationToken cancellation = default) =>
        RequestCompletedAsync(
            "SetSceneItemEnabled",
            new { sceneName, sceneItemId, sceneItemEnabled },
            cancellation);

    public async Task<JsonElement> GetSceneItemTransformAsync(
        string sceneName,
        int sceneItemId,
        CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "GetSceneItemTransform", new { sceneName, sceneItemId }, cancellation)
            .ConfigureAwait(false);
        return response.GetProperty("sceneItemTransform").Clone();
    }

    public Task SetSceneItemTransformAsync(
        string sceneName,
        int sceneItemId,
        object sceneItemTransform,
        CancellationToken cancellation = default) =>
        RequestCompletedAsync(
            "SetSceneItemTransform",
            new { sceneName, sceneItemId, sceneItemTransform },
            cancellation);

    public async Task<ObsMediaStatus> GetMediaInputStatusAsync(
        string inputName, CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "GetMediaInputStatus", new { inputName }, cancellation).ConfigureAwait(false);
        return new(
            ReadMediaState(response),
            ReadNullableInt64(response, "mediaCursor"),
            ReadNullableInt64(response, "mediaDuration"));
    }

    private static ObsMediaState ReadMediaState(JsonElement response) =>
        response.TryGetProperty("mediaState", out var state) &&
        state.ValueKind == JsonValueKind.String
            ? ParseMediaState(state.GetString())
            : ObsMediaState.Unknown;

    // obs-websocket reports the cursor and duration of a source that holds no file as null, which is
    // exactly the state right after a local file switch; reading them as numbers threw and aborted the
    // step that had just pointed the source at its new file.
    private static long? ReadNullableInt64(JsonElement response, string property) =>
        response.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var number)
            ? number
            : null;

    public Task TriggerMediaInputActionAsync(
        string inputName,
        ObsMediaInputAction action,
        CancellationToken cancellation = default) =>
        RequestCompletedAsync(
            "TriggerMediaInputAction",
            new
            {
                inputName,
                mediaAction = action switch
                {
                    ObsMediaInputAction.Play => "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_PLAY",
                    ObsMediaInputAction.Pause => "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_PAUSE",
                    ObsMediaInputAction.Stop => "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_STOP",
                    ObsMediaInputAction.Restart => "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_RESTART",
                    _ => throw new ArgumentOutOfRangeException(nameof(action))
                }
            },
            cancellation);

    public async Task<ObsAudioMonitorType> GetInputAudioMonitorTypeAsync(
        string inputName, CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "GetInputAudioMonitorType", new { inputName }, cancellation).ConfigureAwait(false);
        return response.GetProperty("monitorType").GetString() switch
        {
            "OBS_MONITORING_TYPE_NONE" => ObsAudioMonitorType.None,
            "OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT" =>
                ObsAudioMonitorType.MonitorAndOutput,
            "OBS_MONITORING_TYPE_MONITOR_ONLY" =>
                ObsAudioMonitorType.MonitorOnly,
            _ => ObsAudioMonitorType.Unknown
        };
    }

    public Task SetInputAudioMonitorTypeAsync(
        string inputName,
        ObsAudioMonitorType monitorType,
        CancellationToken cancellation = default) =>
        RequestCompletedAsync(
            "SetInputAudioMonitorType",
            new
            {
                inputName,
                monitorType = monitorType switch
                {
                    ObsAudioMonitorType.None => "OBS_MONITORING_TYPE_NONE",
                    ObsAudioMonitorType.MonitorAndOutput =>
                        "OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT",
                    _ => throw new ArgumentOutOfRangeException(nameof(monitorType))
                }
            },
            cancellation);

    public async Task<bool> GetInputMuteAsync(
        string inputName, CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "GetInputMute", new { inputName }, cancellation).ConfigureAwait(false);
        return response.GetProperty("inputMuted").GetBoolean();
    }

    public Task SetInputMuteAsync(
        string inputName,
        bool inputMuted,
        CancellationToken cancellation = default) =>
        RequestCompletedAsync(
            "SetInputMute", new { inputName, inputMuted }, cancellation);

    public async Task<bool> GetVirtualCamStatusAsync(
        CancellationToken cancellation = default)
    {
        var response = await RequestAsync(
            "GetVirtualCamStatus", cancellation: cancellation).ConfigureAwait(false);
        return response.GetProperty("outputActive").GetBoolean();
    }

    public Task StartVirtualCamAsync(
        CancellationToken cancellation = default) =>
        RequestCompletedAsync("StartVirtualCam", cancellation: cancellation);

    public Task StopVirtualCamAsync(
        CancellationToken cancellation = default) =>
        RequestCompletedAsync("StopVirtualCam", cancellation: cancellation);

    public async Task<JsonElement> RequestAsync(
        string requestType,
        object? requestData = null,
        CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestType);
        var started = TimeProvider.System.GetTimestamp();
        var requestId = Guid.NewGuid().ToString("N");
        var dispatchState = AutoUIDispatchState.NotDispatched;
        JsonElement? requestDiagnostic = null;
        JsonElement? responseDiagnostic = null;
        int? statusCode = null;
        string? statusComment = null;
        string? exceptionType = null;
        string? exceptionMessage = null;
        try { requestDiagnostic = ObsDiagnosticData.Capture(requestData); }
        catch { }
        try
        {
            var response = await RequestCoreAsync(
                    requestType,
                    requestData,
                    requestId,
                    () => dispatchState = AutoUIDispatchState.Unknown,
                    () => dispatchState = AutoUIDispatchState.Dispatched,
                    cancellation)
                .ConfigureAwait(false);
            responseDiagnostic = ObsDiagnosticData.Sanitize(response.ResponseData);
            statusCode = response.StatusCode;
            statusComment = response.StatusComment;
            return response.ResponseData;
        }
        catch (ObsRequestException error)
        {
            responseDiagnostic = error.ResponseData is { } data
                ? ObsDiagnosticData.Sanitize(data)
                : null;
            statusCode = error.StatusCode;
            statusComment = error.Comment;
            exceptionType = error.GetType().Name;
            exceptionMessage = DiagnosticExceptionMessage(error);
            throw;
        }
        catch (Exception error)
        {
            exceptionType = error.GetType().Name;
            exceptionMessage = DiagnosticExceptionMessage(error);
            throw;
        }
        finally
        {
            AutoUICallbacks.Invoke(
                OperationCompleted,
                new(
                    requestId,
                    requestType,
                    requestDiagnostic,
                    responseDiagnostic,
                    exceptionType is null,
                    dispatchState,
                    statusCode,
                    statusComment,
                    exceptionType,
                    exceptionMessage,
                    TimeProvider.System.GetElapsedTime(started)));
        }
    }

    private async Task<ObsWebSocketResponse> RequestCoreAsync(
        string requestType,
        object? requestData,
        string requestId,
        Action dispatchStarted,
        Action dispatchCompleted,
        CancellationToken cancellation)
    {
        if (!IsConnected)
            await ConnectAsync(cancellation).ConfigureAwait(false);

        var message = new
        {
            op = 6,
            d = new
            {
                requestType,
                requestId,
                requestData
            }
        };
        var text = JsonSerializer.Serialize(message, ObsProtocolJson.Options);
        var bytes = Encoding.UTF8.GetBytes(text);
        var socket = _socket ?? throw new ObsConnectionException("OBS socket is unavailable.");
        var completion = new TaskCompletionSource<ObsWebSocketResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(requestId, completion))
            throw new InvalidOperationException("OBS request identifier collision.");

        try
        {
            await _sendGate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                dispatchStarted();
                await socket.SendAsync(
                    bytes,
                    WebSocketMessageType.Text,
                    true,
                    cancellation).ConfigureAwait(false);
                dispatchCompleted();
            }
            finally
            {
                _sendGate.Release();
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _pending.TryRemove(requestId, out _);
            throw new ObsOperationUnknownException(
                requestType,
                $"OBS request '{requestType}' may have been dispatched because its socket write failed.",
                error,
                requestId);
        }
        catch (OperationCanceledException)
        {
            _pending.TryRemove(requestId, out _);
            throw;
        }

        using var timeout = new CancellationTokenSource(
            _options.EffectiveRequestTimeout, TimeProvider.System);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellation, timeout.Token);
        try
        {
            return await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (
            timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            _pending.TryRemove(requestId, out _);
            throw new ObsOperationUnknownException(
                requestType,
                $"OBS request '{requestType}' was dispatched but no response arrived before the timeout.",
                error,
                requestId);
        }
        catch (OperationCanceledException)
        {
            _pending.TryRemove(requestId, out _);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _connectGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await AbortConnectionAsync().ConfigureAwait(false);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    internal static string CreateAuthentication(
        string password, string salt, string challenge)
    {
        var secret = Convert.ToBase64String(
            SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
        return Convert.ToBase64String(
            SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
    }

    private async Task RequestCompletedAsync(
        string requestType,
        object? requestData = null,
        CancellationToken cancellation = default) =>
        await RequestAsync(requestType, requestData, cancellation).ConfigureAwait(false);

    private async Task ReceiveLoopAsync(
        ClientWebSocket socket, CancellationToken cancellation)
    {
        try
        {
            var buffer = new byte[64 * 1024];
            while (!cancellation.IsCancellationRequested &&
                   socket.State == WebSocketState.Open)
            {
                using var stream = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(
                        buffer, cancellation).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        FailPending(new ObsOperationUnknownException(
                            "Unknown",
                            "OBS WebSocket closed while requests were in progress."));
                        return;
                    }
                    stream.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                using var message = JsonDocument.Parse(stream.ToArray());
                await HandleMessageAsync(
                    message.RootElement, cancellation).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _connected = false;
            _identified?.TrySetException(new ObsConnectionException(
                "OBS WebSocket receive loop stopped.", error));
            FailPending(new ObsOperationUnknownException(
                "Unknown",
                "OBS WebSocket disconnected while requests were in progress.",
                error));
        }
        finally
        {
            _connected = false;
            _identified?.TrySetException(new ObsConnectionException(
                "OBS WebSocket closed before identification completed."));
        }
    }

    private async Task HandleMessageAsync(
        JsonElement message, CancellationToken cancellation)
    {
        var operation = message.GetProperty("op").GetInt32();
        var data = message.GetProperty("d");
        switch (operation)
        {
            case 0:
                await IdentifyAsync(data, cancellation).ConfigureAwait(false);
                break;
            case 2:
                _connected = true;
                _identified?.TrySetResult(true);
                break;
            case 5:
                if (_eventHandler is null) break;
                var eventMessage = new ObsEvent(
                    data.GetProperty("eventType").GetString() ?? "",
                    data.GetProperty("eventIntent").GetInt32(),
                    data.TryGetProperty("eventData", out var eventData)
                        ? eventData.Clone()
                        : null);
                await _events.Writer.WriteAsync(eventMessage, cancellation)
                    .ConfigureAwait(false);
                break;
            case 7:
                CompleteRequest(data);
                break;
        }
    }

    private async Task IdentifyAsync(
        JsonElement hello, CancellationToken cancellation)
    {
        string? authentication = null;
        if (hello.TryGetProperty("authentication", out var auth))
        {
            if (string.IsNullOrWhiteSpace(_options.Password))
                throw new ObsConnectionException(
                    "OBS requires authentication, but the configured password is missing.");
            authentication = CreateAuthentication(
                _options.Password,
                auth.GetProperty("salt").GetString() ?? "",
                auth.GetProperty("challenge").GetString() ?? "");
        }

        var identify = new
        {
            op = 1,
            d = new
            {
                rpcVersion = 1,
                authentication,
                eventSubscriptions = (int)_options.EventSubscriptions
            }
        };
        var bytes = Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(identify, ObsProtocolJson.Options));
        var socket = _socket ?? throw new ObsConnectionException("OBS socket is unavailable.");
        await _sendGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(
                bytes,
                WebSocketMessageType.Text,
                true,
                cancellation).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private void CompleteRequest(JsonElement response)
    {
        var requestId = response.GetProperty("requestId").GetString() ?? "";
        var requestType = response.TryGetProperty("requestType", out var requestProperty)
            ? requestProperty.GetString() ?? ""
            : "";
        if (!_pending.TryRemove(requestId, out var completion)) return;

        var status = response.GetProperty("requestStatus");
        var code = status.GetProperty("code").GetInt32();
        var comment = status.TryGetProperty("comment", out var commentProperty)
            ? commentProperty.GetString()
            : null;
        var responseData = response.TryGetProperty("responseData", out var data)
            ? data.Clone()
            : JsonSerializer.SerializeToElement(new { });
        if (!status.GetProperty("result").GetBoolean())
        {
            completion.TrySetException(
                new ObsRequestException(
                    requestType,
                    code,
                    comment,
                    requestId: requestId,
                    responseData: ObsDiagnosticData.Sanitize(responseData)));
            return;
        }

        completion.TrySetResult(new(code, comment, responseData));
    }

    private async Task EventLoopAsync(CancellationToken cancellation)
    {
        try
        {
            await foreach (var obsEvent in _events.Reader.ReadAllAsync(cancellation))
                await _eventHandler!(obsEvent, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
    }

    private async Task ResetConnectionAsync()
    {
        if (_socket is not null || _shutdown is not null)
            await AbortConnectionAsync().ConfigureAwait(false);
        _events.Writer.TryComplete();
        _events = Channel.CreateUnbounded<ObsEvent>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
    }

    private async Task AbortConnectionAsync()
    {
        _connected = false;
        if (_socket is not null)
        {
            try
            {
                if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    using var closeTimeout = new CancellationTokenSource(
                        TimeSpan.FromSeconds(2), TimeProvider.System);
                    await _socket.CloseAsync(
                            WebSocketCloseStatus.NormalClosure,
                            "closing",
                            closeTimeout.Token)
                        .ConfigureAwait(false);
                }
                else
                    _socket.Abort();
            }
            catch
            {
                _socket.Abort();
            }
        }
        if (_shutdown is not null)
            await _shutdown.CancelAsync().ConfigureAwait(false);
        if (_receiveLoop is not null)
        {
            try
            {
                await _receiveLoop
                    .WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _socket?.Abort();
            }
            catch { }
        }
        if (_eventLoop is not null)
        {
            try
            {
                await _eventLoop
                    .WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException) { }
            catch { }
        }
        FailPending(new ObsOperationUnknownException(
            "Unknown", "OBS WebSocket connection was closed before a response arrived."));
        _socket?.Dispose();
        _shutdown?.Dispose();
        _socket = null;
        _shutdown = null;
        _receiveLoop = null;
        _eventLoop = null;
        _identified = null;
    }

    private void FailPending(Exception error)
    {
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var completion))
                completion.TrySetException(error);
        }
    }

    private static IReadOnlyList<T> ReadArray<T>(
        JsonElement response, string property)
    {
        var json = response.GetProperty(property);
        return json.Deserialize<T[]>(ObsProtocolJson.Options) ?? [];
    }

    private static ObsMediaState ParseMediaState(string? value) =>
        value switch
        {
            "OBS_MEDIA_STATE_NONE" => ObsMediaState.None,
            "OBS_MEDIA_STATE_PLAYING" => ObsMediaState.Playing,
            "OBS_MEDIA_STATE_OPENING" => ObsMediaState.Opening,
            "OBS_MEDIA_STATE_BUFFERING" => ObsMediaState.Buffering,
            "OBS_MEDIA_STATE_PAUSED" => ObsMediaState.Paused,
            "OBS_MEDIA_STATE_STOPPED" => ObsMediaState.Stopped,
            "OBS_MEDIA_STATE_ENDED" => ObsMediaState.Ended,
            "OBS_MEDIA_STATE_ERROR" => ObsMediaState.Error,
            _ => ObsMediaState.Unknown
        };

    private sealed record ObsWebSocketResponse(
        int StatusCode,
        string? StatusComment,
        JsonElement ResponseData);

    private static string DiagnosticExceptionMessage(Exception error)
    {
        var message = Regex.Replace(
            error.Message,
            @"(?:https?|wss?)://\S+",
            "[url]",
            RegexOptions.IgnoreCase);
        return message.Length <= 2048 ? message : message[..2048];
    }
}
