using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Miaosoft.AutoUI.Obs;

namespace Miaosoft.AutoUI.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ObsWebSocketProtocolTests
{
    [TestMethod]
    public async Task ClientSendsExpectedObsRequestShapes()
    {
        await using var server = await ManualObsServer.StartAsync();
        await using var client = new ObsWebSocketClient(
            new ObsWebSocketConnectionOptions(server.Endpoint));
        var diagnostics = new List<ObsWebSocketDiagnostic>();
        client.OperationCompleted += diagnostics.Add;

        await client.ConnectAsync();
        await client.GetVersionAsync();
        await client.CreateInputAsync(
            "Scene",
            "replacement",
            new Dictionary<string, object?>
            {
                ["is_local_file"] = true,
                ["local_file"] = @"C:\media\next.mp4",
                ["looping"] = true
            },
            sceneItemEnabled: false);
        await client.SetSceneItemTransformAsync(
            "Scene",
            41,
            new { positionX = 10, width = 720 });
        await client.SetSceneItemEnabledAsync("Scene", 41, true);
        var active = await client.GetSourceActiveAsync("replacement");
        Assert.IsTrue(active.VideoActive);
        Assert.IsFalse(active.VideoShowing);
        await client.TriggerMediaInputActionAsync(
            "replacement", ObsMediaInputAction.Play);
        await client.SetInputAudioMonitorTypeAsync(
            "replacement", ObsAudioMonitorType.MonitorAndOutput);
        await client.SetInputMuteAsync("replacement", true);
        await client.StartVirtualCamAsync();
        await client.RemoveSceneItemAsync("Scene", 7);
        await client.RemoveInputAsync("old-media");

        await client.DisposeAsync();
        await server.WaitAsync();

        Assert.HasCount(1, server.Identifications);
        Assert.AreEqual(1, server.Identifications[0].GetProperty("op").GetInt32());
        CollectionAssert.AreEqual(
            new[]
            {
                "GetVersion",
                "CreateInput",
                "SetSceneItemTransform",
                "SetSceneItemEnabled",
                "GetSourceActive",
                "TriggerMediaInputAction",
                "SetInputAudioMonitorType",
                "SetInputMute",
                "StartVirtualCam",
                "RemoveSceneItem",
                "RemoveInput"
            },
            server.Requests
                .Select(request => request.GetProperty("d").GetProperty("requestType").GetString())
                .ToArray());
        Assert.HasCount(11, diagnostics);
        Assert.IsTrue(diagnostics.All(item => item.Succeeded && item.ActionDispatched));
        Assert.IsTrue(diagnostics.All(item => item.DispatchState ==
            AutoUIDispatchState.Dispatched));
        Assert.IsTrue(diagnostics.All(item => item.StatusCode == 100));
        Assert.IsTrue(diagnostics.All(item =>
            Guid.TryParseExact(item.RequestId, "N", out _)));
        CollectionAssert.AreEqual(
            server.Requests.Select(request =>
                request.GetProperty("d").GetProperty("requestId").GetString()).ToArray(),
            diagnostics.Select(item => item.RequestId).ToArray());

        var create = RequestData(server.Requests[1]);
        Assert.AreEqual("ffmpeg_source", create.GetProperty("inputKind").GetString());
        Assert.IsTrue(create.GetProperty("inputSettings")
            .GetProperty("is_local_file").GetBoolean());
        Assert.IsFalse(create.GetProperty("sceneItemEnabled").GetBoolean());

        var transform = RequestData(server.Requests[2]);
        Assert.AreEqual(41, transform.GetProperty("sceneItemId").GetInt32());
        Assert.AreEqual(720, transform.GetProperty("sceneItemTransform")
            .GetProperty("width").GetInt32());
        var monitor = RequestData(server.Requests[6]);
        Assert.AreEqual(
            "OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT",
            monitor.GetProperty("monitorType").GetString());
        Assert.IsTrue(RequestData(server.Requests[7])
            .GetProperty("inputMuted").GetBoolean());
    }

    [TestMethod]
    public async Task RpcFailureIsReturnedAsADeclaredFailure()
    {
        await using var server = await ManualObsServer.StartAsync(
            failRequestType: "SetInputMute");
        await using var client = new ObsWebSocketClient(
            new ObsWebSocketConnectionOptions(server.Endpoint));
        ObsWebSocketDiagnostic? diagnostic = null;
        client.OperationCompleted += item => diagnostic = item;
        await client.ConnectAsync();

        var error = await Assert.ThrowsExactlyAsync<ObsRequestException>(
            async () => await client.SetInputMuteAsync("media", true));

        Assert.AreEqual(500, error.StatusCode);
        Assert.IsTrue(error.ActionDispatched);
        Assert.AreEqual("SetInputMute", error.RequestType);
        Assert.IsFalse(diagnostic?.Succeeded);
        Assert.AreEqual(AutoUIDispatchState.Dispatched, diagnostic?.DispatchState);
        Assert.AreEqual(500, diagnostic?.StatusCode);
        Assert.AreEqual("test failure", diagnostic?.StatusComment);
        Assert.AreEqual(nameof(ObsRequestException), diagnostic?.ExceptionType);
        Assert.IsFalse(string.IsNullOrWhiteSpace(diagnostic?.ExceptionMessage));
        Assert.AreEqual(server.Requests.Single().GetProperty("d")
            .GetProperty("requestId").GetString(), diagnostic?.RequestId);
    }

    [TestMethod]
    public async Task OperationCompletedContainsReplayDataWithoutSecretsAndIsolatesSubscribers()
    {
        await using var server = await ManualObsServer.StartAsync();
        await using var client = new ObsWebSocketClient(
            new ObsWebSocketConnectionOptions(server.Endpoint));
        ObsWebSocketDiagnostic? diagnostic = null;
        client.OperationCompleted += _ => throw new InvalidOperationException(
            "subscriber failure");
        client.OperationCompleted += item => diagnostic = item;
        await client.ConnectAsync();

        var response = await client.RequestAsync(
            "DiagnosticReplay",
            new
            {
                source = "fixture",
                password = "request-secret",
                nested = new { access_token = "nested-secret" }
            });

        Assert.AreEqual("fixture", response.GetProperty("echo").GetString());
        Assert.IsNotNull(diagnostic);
        Assert.IsTrue(diagnostic.Succeeded);
        Assert.AreEqual(AutoUIDispatchState.Dispatched, diagnostic.DispatchState);
        Assert.AreEqual(100, diagnostic.StatusCode);
        Assert.AreEqual("DiagnosticReplay", diagnostic.RequestType);
        Assert.AreEqual("fixture", diagnostic.RequestData?.GetProperty("source").GetString());
        Assert.AreEqual("[REDACTED]",
            diagnostic.RequestData?.GetProperty("password").GetString());
        Assert.AreEqual("[REDACTED]",
            diagnostic.RequestData?.GetProperty("nested")
                .GetProperty("access_token").GetString());
        Assert.AreEqual("[REDACTED]",
            diagnostic.ResponseData?.GetProperty("accessToken").GetString());
        Assert.IsFalse(diagnostic.RequestData?.GetRawText()
            .Contains("request-secret", StringComparison.Ordinal));
        Assert.IsFalse(diagnostic.ResponseData?.GetRawText()
            .Contains("response-secret", StringComparison.Ordinal));
        Assert.AreEqual(server.Requests.Single().GetProperty("d")
            .GetProperty("requestId").GetString(), diagnostic.RequestId);
    }

    [TestMethod]
    public async Task EventsAreDeliveredOutsideTheResponseLoop()
    {
        await using var server = await ManualObsServer.StartAsync(sendEvent: true);
        var delivered = new TaskCompletionSource<ObsEvent>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using var client = new ObsWebSocketClient(
            new ObsWebSocketConnectionOptions(
                server.Endpoint,
                EventSubscriptions: ObsEventSubscription.MediaInputs),
            (obsEvent, _) =>
            {
                delivered.TrySetResult(obsEvent);
                return Task.CompletedTask;
            });

        await client.ConnectAsync();
        var observed = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.AreEqual("MediaInputPlaybackStarted", observed.EventType);
        Assert.AreEqual((int)ObsEventSubscription.MediaInputs, observed.EventIntent);
        Assert.AreEqual("media", observed.EventData?.GetProperty("inputName").GetString());
        await client.DisposeAsync();
        await server.WaitAsync();
    }

    [TestMethod]
    public async Task QueryResponsesPopulateTypedStates()
    {
        await using var server = await ManualObsServer.StartAsync();
        await using var client = new ObsWebSocketClient(
            new ObsWebSocketConnectionOptions(server.Endpoint));
        await client.ConnectAsync();

        var inputs = await client.GetInputListAsync();
        var scenes = await client.GetSceneListAsync();
        var settings = await client.GetInputSettingsAsync("media");
        var sceneItems = await client.GetSceneItemListAsync("Scene");
        var transform = await client.GetSceneItemTransformAsync("Scene", 9);
        var media = await client.GetMediaInputStatusAsync("media");
        var monitor = await client.GetInputAudioMonitorTypeAsync("media");
        var mute = await client.GetInputMuteAsync("media");
        var virtualCamera = await client.GetVirtualCamStatusAsync();

        Assert.AreEqual("ffmpeg_source", inputs.Single().InputKind);
        Assert.AreEqual("Scene", scenes.Single().SceneName);
        Assert.AreEqual("ffmpeg_source", settings.InputKind);
        Assert.IsTrue(settings.InputSettings.GetProperty("looping").GetBoolean());
        Assert.IsTrue(sceneItems.Single().SceneItemEnabled);
        Assert.AreEqual(720, transform.GetProperty("width").GetInt32());
        Assert.AreEqual(ObsMediaState.Paused, media.MediaState);
        Assert.AreEqual(ObsAudioMonitorType.MonitorAndOutput, monitor);
        Assert.IsTrue(mute);
        Assert.IsTrue(virtualCamera);

        await client.DisposeAsync();
        await server.WaitAsync();
    }

    [TestMethod]
    public async Task AMediaStatusWithoutAFileReadsNullInsteadOfThrowing()
    {
        // Right after a media source has been pointed at another file OBS has not opened it yet and
        // reports mediaCursor/mediaDuration as null. Reading them as numbers threw and aborted the
        // step that had just switched the file (measured 2026-12-04 in the broadcast flow).
        await using var server = await ManualObsServer.StartAsync(mediaWithoutFile: true);
        await using var client = new ObsWebSocketClient(
            new ObsWebSocketConnectionOptions(server.Endpoint));
        await client.ConnectAsync();

        var media = await client.GetMediaInputStatusAsync("media");

        Assert.AreEqual(ObsMediaState.Stopped, media.MediaState);
        Assert.IsNull(media.MediaCursor);
        Assert.IsNull(media.MediaDuration);

        await client.DisposeAsync();
        await server.WaitAsync();
    }

    [TestMethod]
    public async Task AuthenticationChallengeIsAnsweredInIdentify()
    {
        await using var server = await ManualObsServer.StartAsync(
            requireAuthentication: true);
        await using var client = new ObsWebSocketClient(
            new ObsWebSocketConnectionOptions(
                server.Endpoint,
                "supersecret"));

        await client.ConnectAsync();
        Assert.AreEqual(
            ObsWebSocketClient.CreateAuthentication(
                "supersecret", "salt", "challenge"),
            server.Identifications.Single()
                .GetProperty("d").GetProperty("authentication").GetString());

        await client.DisposeAsync();
        await server.WaitAsync();
    }

    private static JsonElement RequestData(JsonElement request) =>
        request.GetProperty("d").GetProperty("requestData");
}

internal sealed class ManualObsServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly Uri _endpoint;
    private readonly string? _failRequestType;
    private readonly bool _sendEvent;
    private readonly bool _requireAuthentication;
    private readonly bool _mediaWithoutFile;
    private readonly Task _loop;
    private TcpClient? _client;

    private ManualObsServer(
        TcpListener listener,
        string? failRequestType,
        bool sendEvent,
        bool requireAuthentication,
        bool mediaWithoutFile)
    {
        _listener = listener;
        _endpoint = new Uri(
            $"ws://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        _failRequestType = failRequestType;
        _sendEvent = sendEvent;
        _requireAuthentication = requireAuthentication;
        _mediaWithoutFile = mediaWithoutFile;
        _loop = RunAsync();
    }

    public Uri Endpoint => _endpoint;
    public List<JsonElement> Identifications { get; } = [];
    public List<JsonElement> Requests { get; } = [];

    public static Task<ManualObsServer> StartAsync(
        string? failRequestType = null,
        bool sendEvent = false,
        bool requireAuthentication = false,
        bool mediaWithoutFile = false)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return Task.FromResult(new ManualObsServer(
            listener, failRequestType, sendEvent, requireAuthentication, mediaWithoutFile));
    }

    public async Task WaitAsync() => await _loop;

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _listener.Stop();
        try { await _loop; }
        catch (ObjectDisposedException) { }
    }

    private async Task RunAsync()
    {
        _client = await _listener.AcceptTcpClientAsync();
        await using var stream = _client.GetStream();
        await AcceptWebSocketAsync(stream);
        object hello = _requireAuthentication
            ? new
            {
                op = 0,
                d = new
                {
                    obsWebSocketVersion = "5.0.0-test",
                    rpcVersion = 1,
                    authentication = new
                    {
                        salt = "salt",
                        challenge = "challenge"
                    }
                }
            }
            : new
            {
                op = 0,
                d = new
                {
                    obsWebSocketVersion = "5.0.0-test",
                    rpcVersion = 1
                }
            };
        await SendAsync(stream, hello);

        var identify = await ReceiveJsonAsync(stream);
        Identifications.Add(identify);
        await SendAsync(stream, new
        {
            op = 2,
            d = new
            {
                negotiatedRpcVersion = 1
            }
        });
        if (_sendEvent)
            await SendAsync(stream, new
            {
                op = 5,
                d = new
                {
                    eventType = "MediaInputPlaybackStarted",
                    eventIntent = (int)ObsEventSubscription.MediaInputs,
                    eventData = new { inputName = "media" }
                }
            });

        while (_client.Connected)
        {
            JsonElement request;
            try
            {
                request = await ReceiveJsonAsync(stream);
            }
            catch (EndOfStreamException)
            {
                break;
            }
            if (request.ValueKind == JsonValueKind.Null) break;
            Requests.Add(request);
            var d = request.GetProperty("d");
            var requestType = d.GetProperty("requestType").GetString() ?? "";
            var requestId = d.GetProperty("requestId").GetString() ?? "";
            var failure = string.Equals(
                requestType, _failRequestType, StringComparison.Ordinal);
            object responseData = requestType switch
            {
                "GetVersion" => new
                {
                    obsVersion = "test",
                    obsWebSocketVersion = "5.0.0-test",
                    rpcVersion = 1,
                    platform = "windows",
                    platformDescription = "test"
                },
                "CreateInput" => new
                {
                    sceneItemId = 41,
                    inputUuid = "input-uuid"
                },
                "GetSourceActive" => new
                {
                    videoActive = true,
                    videoShowing = false
                },
                "GetInputList" => new
                {
                    inputs = new[]
                    {
                        new
                        {
                            inputName = "media",
                            inputUuid = "input-uuid",
                            inputKind = "ffmpeg_source",
                            unversionedInputKind = "ffmpeg_source"
                        }
                    }
                },
                "GetSceneList" => new
                {
                    scenes = new[]
                    {
                        new
                        {
                            sceneName = "Scene",
                            sceneUuid = "scene-uuid"
                        }
                    }
                },
                "GetInputSettings" => new
                {
                    inputKind = "ffmpeg_source",
                    inputSettings = new
                    {
                        local_file = @"C:\media\current.mp4",
                        looping = true
                    }
                },
                "GetSceneItemList" => new
                {
                    sceneItems = new[]
                    {
                        new
                        {
                            sceneItemId = 9,
                            sourceName = "media",
                            sourceUuid = "input-uuid",
                            sourceType = "OBS_SOURCE_TYPE_INPUT",
                            inputKind = "ffmpeg_source",
                            sceneItemEnabled = true,
                            sceneItemTransform = new { width = 720 }
                        }
                    }
                },
                "GetSceneItemTransform" => new
                {
                    sceneItemTransform = new
                    {
                        width = 720,
                        height = 1280
                    }
                },
                "GetMediaInputStatus" => _mediaWithoutFile
                    ? (object)new
                    {
                        // A source that has not opened a file yet reports both as null.
                        mediaState = "OBS_MEDIA_STATE_STOPPED",
                        mediaCursor = (long?)null,
                        mediaDuration = (long?)null
                    }
                    : new
                    {
                        mediaState = "OBS_MEDIA_STATE_PAUSED",
                        mediaCursor = 1000,
                        mediaDuration = 5000
                    },
                "GetInputAudioMonitorType" => new
                {
                    monitorType = "OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT"
                },
                "GetInputMute" => new
                {
                    inputMuted = true
                },
                "GetVirtualCamStatus" => new
                {
                    outputActive = true
                },
                "DiagnosticReplay" => new
                {
                    echo = "fixture",
                    accessToken = "response-secret"
                },
                "GetSceneItemEnabled" => new
                {
                    sceneItemEnabled = true
                },
                _ => new { }
            };
            await SendAsync(stream, new
            {
                op = 7,
                d = new
                {
                    requestType,
                    requestId,
                    requestStatus = new
                    {
                        result = !failure,
                        code = failure ? 500 : 100,
                        comment = failure ? "test failure" : ""
                    },
                    responseData
                }
            });
        }
    }

    private static async Task AcceptWebSocketAsync(NetworkStream stream)
    {
        using var request = new MemoryStream();
        var buffer = new byte[1];
        while (!request.ToArray().AsSpan().EndsWith("\r\n\r\n"u8))
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0) throw new EndOfStreamException();
            request.Write(buffer, 0, read);
        }
        var headers = Encoding.ASCII.GetString(request.ToArray());
        var key = headers.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Single(line => line.StartsWith(
                "Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
            .Split(':', 2)[1].Trim();
        var accept = Convert.ToBase64String(
            SHA1.HashData(Encoding.ASCII.GetBytes(
                key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var response = Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n\r\n");
        await stream.WriteAsync(response);
    }

    private static async Task<JsonElement> ReceiveJsonAsync(NetworkStream stream)
    {
        var header = new byte[2];
        await ReadExactlyAsync(stream, header);
        var opcode = header[0] & 0x0F;
        if (opcode == 0x08)
            return JsonSerializer.SerializeToElement<object?>(null);
        var masked = (header[1] & 0x80) != 0;
        long length = header[1] & 0x7F;
        if (length == 126)
        {
            var extended = new byte[2];
            await ReadExactlyAsync(stream, extended);
            if (BitConverter.IsLittleEndian) Array.Reverse(extended);
            length = BitConverter.ToUInt16(extended);
        }
        else if (length == 127)
        {
            var extended = new byte[8];
            await ReadExactlyAsync(stream, extended);
            if (BitConverter.IsLittleEndian) Array.Reverse(extended);
            length = BitConverter.ToInt64(extended);
        }
        var mask = new byte[4];
        if (masked) await ReadExactlyAsync(stream, mask);
        var payload = new byte[length];
        await ReadExactlyAsync(stream, payload);
        if (masked)
            for (var index = 0; index < payload.Length; index++)
                payload[index] ^= mask[index % 4];
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    private static async Task SendAsync(
        NetworkStream stream, object value)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value);
        using var message = new MemoryStream();
        message.WriteByte(0x81);
        if (payload.Length <= 125)
        {
            message.WriteByte((byte)payload.Length);
        }
        else if (payload.Length <= ushort.MaxValue)
        {
            message.WriteByte(126);
            var length = BitConverter.GetBytes((ushort)payload.Length);
            if (BitConverter.IsLittleEndian) Array.Reverse(length);
            message.Write(length);
        }
        else
        {
            throw new InvalidOperationException("Test message is too large.");
        }
        message.Write(payload);
        await stream.WriteAsync(message.ToArray());
    }

    private static async Task ReadExactlyAsync(
        NetworkStream stream, byte[] buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(
                buffer.AsMemory(read, buffer.Length - read));
            if (count == 0) throw new EndOfStreamException();
            read += count;
        }
    }
}
