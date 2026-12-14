using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using QQBot;
using QQBot.Net;
using QQBot.Net.Rest;
using QQBot.Net.WebSockets;
using QQBot.WebSocket;
using Headers = System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string, System.Collections.Generic.IEnumerable<string>>>;

// Exercise the public client with offline REST and WebSocket transports only.
var gateway = new FakeGateway();
var client = new QQBotSocketClient(new QQBotSocketConfig
{
    GatewayHost = "wss://example.invalid/", RestClientProvider = _ => gateway,
    WebSocketProvider = () => gateway, ConnectionTimeout = 5000
});
var session = Guid.NewGuid();
var user = new { id = 42, username = "test" };
var ready = new { op = 0, t = "READY", s = 1, d = new { session_id = session, version = 1, user, shard = new[] { 0, 1 } } };
int readyCount = 0;
client.Ready += () => { readyCount++; return Task.CompletedTask; };
client.Log += log => { Console.WriteLine(log); return Task.CompletedTask; };
await client.LoginAsync(123, TokenType.AppSecret, new string('x', 32));
await client.StartAsync();
await gateway.Expect(2);
await gateway.Receive(ready);
// Simulate an idle connection reaching the refresh window without any REST requests.
const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
var api = typeof(QQBotSocketClient).GetProperty("ApiClient", instance)!.GetValue(client)!;
api.GetType().BaseType!.GetProperty("AccessTokenExpiresAt", instance)!
    .SetValue(api, DateTimeOffset.UtcNow.AddSeconds(10));
await gateway.Receive(new { op = 7, s = 0 });
var resume = await gateway.Expect(6);
if (gateway.Issued != 2) throw new Exception("Did not refresh a nearly expired token before Resume");
if (resume.GetProperty("session_id").GetGuid() != session || resume.GetProperty("seq").GetInt32() != 1)
    throw new Exception("Lost session or dispatch sequence");
await gateway.Receive(new { op = 0, t = "RESUMED", s = 2, d = "" });
if (readyCount != 1) throw new Exception("Resume incorrectly raised Ready");
await gateway.Receive(new { op = 7 });
var second = await gateway.Expect(6);
if (second.GetProperty("seq").GetInt32() != 2) throw new Exception("Stale dispatch sequence");
await gateway.Receive(new { op = 9, d = false });
await gateway.Expect(2);
await gateway.Receive(ready);
foreach (var code in new[] { 4004, 4006, 4007 })
{
    int issued = gateway.Issued;
    await gateway.Receive(new { op = 7 });
    await gateway.Expect(6);
    await gateway.Close(code);
    await gateway.Expect(2);
    if (code == 4004 && issued == gateway.Issued) throw new Exception("Rejected token was reused");
    await gateway.Receive(ready);
}
if (readyCount != 5) throw new Exception("Incorrect number of fresh sessions");
await client.StopAsync();
Console.WriteLine("Gateway reconnect scenarios passed");

sealed class FakeGateway : IWebSocketClient, IRestClient
{
    private readonly Channel<JsonElement> _frames = Channel.CreateUnbounded<JsonElement>();
    public int Issued { get; private set; }
    public event Func<byte[], int, int, Task>? BinaryMessage { add { } remove { } }
    public event Func<string, Task>? TextMessage;
    public event Func<Exception, Task>? Closed;
    public Task Receive(object value) => TextMessage!(JsonSerializer.Serialize(value));
    public Task Close(int code) => Closed!(new WebSocketClosedException(code));
    public void SetHeader(string key, string? value) { }
    public void SetKeepAliveInterval(TimeSpan interval) { }
    public void SetCancellationToken(CancellationToken token) { }
    public void Dispose() { }
    public Task ConnectAsync(string host) => Task.CompletedTask;
    public Task DisconnectAsync(int closeCode) => Task.CompletedTask;
    public Task SendAsync(byte[] data, int index, int count, bool isText)
    {
        var frame = JsonSerializer.Deserialize<JsonElement>(data.AsSpan(index, count));
        if (frame.GetProperty("op").GetInt32() != 1) _frames.Writer.TryWrite(frame);
        return Task.CompletedTask;
    }
    public async Task<JsonElement> Expect(int expected)
    {
        var frame = await _frames.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        if (frame.GetProperty("op").GetInt32() != expected) throw new Exception($"Expected op {expected}");
        var body = frame.GetProperty("d");
        if (body.GetProperty("token").GetString() != $"QQBot offline-{Issued}")
            throw new Exception($"Op {expected} did not use the current access token");
        return body;
    }
    private static Task<RestResponse> Reply(object value)
    {
        var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(value));
        var ctor = typeof(RestResponse).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
        return Task.FromResult((RestResponse)ctor.Invoke([HttpStatusCode.OK, new Dictionary<string, string?>(),
            stream, new MediaTypeHeaderValue("application/json")]));
    }
    public Task<RestResponse> SendAsync(HttpMethod method, string path, string json, CancellationToken ct,
        string? reason, Headers? headers) => path.EndsWith("getAppAccessToken")
        ? Reply(new { access_token = $"offline-{++Issued}", expires_in = 7200 })
        : SendAsync(method, path, ct, reason, headers);
    public Task<RestResponse> SendAsync(HttpMethod method, string path, CancellationToken ct, string? reason,
        Headers? headers) => path.Contains("guilds") ? Reply(Array.Empty<object>()) :
        path.EndsWith("users/@me") ? Reply(new { id = 42, username = "test" }) : throw new Exception(path);
    public Task<RestResponse> SendAsync(HttpMethod method, string path, IReadOnlyDictionary<string, object> args,
        CancellationToken ct, string? reason, Headers? headers) => throw new NotSupportedException();
}
