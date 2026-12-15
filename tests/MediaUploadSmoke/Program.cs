using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using QQBot;
using QQBot.Net;
using QQBot.Net.Rest;
using QQBot.Rest;

var transport = new FakeRestClient();
using QQBotRestClient client = new(new QQBotRestConfig
{
    RestClientProvider = _ => transport,
    DefaultRetryMode = RetryMode.AlwaysFail
});
await client.LoginAsync(123, TokenType.AppSecret, "test-secret", validateToken: false);

IGroupChannel channel = DispatchProxy.Create<IGroupChannel, GroupChannelProxy>();
((GroupChannelProxy)(object)channel).GroupId = Guid.NewGuid();

MediaUploadDescriptor descriptor = new(AttachmentType.Image, "smoke.png", 3, "md5", "sha1", "md5-prefix");
MediaUploadPart[] parts =
[
    new(0, 1, new Uri("https://upload.example/0")),
    new(1, 1, new Uri("https://upload.example/1")),
    new(2, 1, new Uri("https://upload.example/2"))
];
RestMediaUploadSession session = new(channel, client, descriptor, "upload-id", 1, parts,
    new MediaUploadConfiguration(2, TimeSpan.FromSeconds(10), TimeSpan.Zero));

try
{
    await session.CompleteAsync();
    throw new Exception("An upload with unconfirmed parts was completed.");
}
catch (InvalidOperationException)
{
}

await Task.WhenAll(
    session.ConfirmPartAsync(new MediaUploadPartCompletion(0, 1, "part-0")),
    session.ConfirmPartAsync(new MediaUploadPartCompletion(0, 1, "part-0")),
    session.ConfirmPartAsync(new MediaUploadPartCompletion(0, 1, "part-0")),
    session.ConfirmPartAsync(new MediaUploadPartCompletion(1, 1, "part-1")));
if (transport.MaximumConcurrentConfirmations < 2)
    throw new Exception("Different part confirmations were serialized.");
if (transport.ConfirmationCount != 2)
    throw new Exception("Concurrent confirmations for the same part were not coalesced.");

int callsBeforeDuplicate = transport.ConfirmationCount;
await Task.WhenAll(
    session.ConfirmPartAsync(new MediaUploadPartCompletion(0, 1, "part-0")),
    session.ConfirmPartAsync(new MediaUploadPartCompletion(0, 1, "part-0")));
if (transport.ConfirmationCount != callsBeforeDuplicate)
    throw new Exception("A confirmed part was sent to the server more than once.");

transport.FailNextConfirmationForPart(2);
try
{
    await session.ConfirmPartAsync(new MediaUploadPartCompletion(2, 1, "part-2"));
    throw new Exception("The simulated confirmation failure was not observed.");
}
catch (HttpException)
{
}

await session.ConfirmPartAsync(new MediaUploadPartCompletion(2, 1, "part-2"));
MediaUploadResult result = await session.CompleteAsync();
if (result.Attachment.GroupMediaFileInfo?.FileInfo != "file-info")
    throw new Exception("Upload completion did not return the expected group attachment.");

Console.WriteLine("Concurrent confirmations, duplicate suppression, retry after failure, and completion passed.");

public class GroupChannelProxy : DispatchProxy
{
    public Guid GroupId { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == "get_Id" && targetMethod.ReturnType == typeof(Guid))
            return GroupId;
        if (targetMethod?.Name == "get_Id" && targetMethod.ReturnType == typeof(string))
            return GroupId.ToString("N");
        throw new NotSupportedException(targetMethod?.Name);
    }
}

sealed class FakeRestClient : IRestClient
{
    private int _activeConfirmations;
    private int _maximumConcurrentConfirmations;
    private int _confirmationCount;
    private int _failNextPart = -1;

    public int MaximumConcurrentConfirmations => Volatile.Read(ref _maximumConcurrentConfirmations);
    public int ConfirmationCount => Volatile.Read(ref _confirmationCount);

    public void FailNextConfirmationForPart(int partIndex) => Interlocked.Exchange(ref _failNextPart, partIndex);
    public void SetHeader(string key, string? value) { }
    public void SetCancellationToken(CancellationToken cancellationToken) { }
    public void Dispose() { }

    public Task<RestResponse> SendAsync(HttpMethod method, string endpoint, string json,
        CancellationToken cancellationToken, string? reason = null,
        IEnumerable<KeyValuePair<string, IEnumerable<string>>>? requestHeaders = null)
    {
        if (endpoint.EndsWith("getAppAccessToken", StringComparison.Ordinal))
            return Reply(HttpStatusCode.OK, """{"access_token":"offline-token","expires_in":7200}""");

        if (endpoint.Contains("upload_part_finish", StringComparison.Ordinal))
            return ConfirmPartAsync(json, cancellationToken);

        if (endpoint.EndsWith("/files", StringComparison.Ordinal))
            return Reply(HttpStatusCode.OK, """{"file_uuid":"file-id","file_info":"file-info","ttl":3600}""");

        throw new NotSupportedException(endpoint);
    }

    public Task<RestResponse> SendAsync(HttpMethod method, string endpoint, CancellationToken cancellationToken,
        string? reason = null, IEnumerable<KeyValuePair<string, IEnumerable<string>>>? requestHeaders = null)
    {
        if (endpoint.EndsWith("users/@me", StringComparison.Ordinal))
            return Reply(HttpStatusCode.OK, """{"id":42,"username":"test"}""");
        throw new NotSupportedException(endpoint);
    }

    public Task<RestResponse> SendAsync(HttpMethod method, string endpoint,
        IReadOnlyDictionary<string, object> multipartParams, CancellationToken cancellationToken,
        string? reason = null, IEnumerable<KeyValuePair<string, IEnumerable<string>>>? requestHeaders = null) =>
        throw new NotSupportedException(endpoint);

    private async Task<RestResponse> ConfirmPartAsync(string json, CancellationToken cancellationToken)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        int partIndex = document.RootElement.GetProperty("part_index").GetInt32();
        Interlocked.Increment(ref _confirmationCount);
        int active = Interlocked.Increment(ref _activeConfirmations);
        UpdateMaximum(active);
        try
        {
            await Task.Delay(150, cancellationToken);
            if (Interlocked.CompareExchange(ref _failNextPart, -1, partIndex) == partIndex)
                return await Reply(HttpStatusCode.BadRequest, string.Empty);
            return await Reply(HttpStatusCode.OK, string.Empty);
        }
        finally
        {
            Interlocked.Decrement(ref _activeConfirmations);
        }
    }

    private void UpdateMaximum(int candidate)
    {
        int previous;
        while (candidate > (previous = Volatile.Read(ref _maximumConcurrentConfirmations))
               && Interlocked.CompareExchange(ref _maximumConcurrentConfirmations, candidate, previous) != previous)
        {
        }
    }

    private static Task<RestResponse> Reply(HttpStatusCode statusCode, string json)
    {
        MemoryStream stream = new(System.Text.Encoding.UTF8.GetBytes(json));
        ConstructorInfo constructor = typeof(RestResponse).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
            .Single();
        return Task.FromResult((RestResponse)constructor.Invoke([
            statusCode, new Dictionary<string, string?>(), stream, new MediaTypeHeaderValue("application/json")
        ]));
    }
}
