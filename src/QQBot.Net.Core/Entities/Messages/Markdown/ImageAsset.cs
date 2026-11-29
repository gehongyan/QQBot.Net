using System.Diagnostics;
#if !NET9_0_OR_GREATER
using Lock = System.Object;
#endif

namespace QQBot;

/// <summary>
///     表示已上传、可由此机器人在 Markdown 消息中引用的图片素材。
/// </summary>
[DebuggerDisplay("{DebuggerDisplay,nq}")]
public class ImageAsset : IEntity<string>, IDeletable
{
    private readonly IQQBotClient _client;
    private readonly Lock _timestampLock = new();
    private DateTimeOffset _expiresAt;
    private bool _areTimestampsEstimated;

    /// <summary>
    ///     获取素材标识。
    /// </summary>
    public string Id { get; }

    /// <summary>
    ///     获取可直接写入 Markdown 图片语法的引用。
    /// </summary>
    public Uri Url { get; }

    /// <summary>
    ///     获取滑动有效期窗口。上传时采用平台返回值，查询时采用平台规定的 90 天窗口。
    /// </summary>
    public TimeSpan TimeToLive { get; }

    /// <summary>
    ///     获取短期有效的预览链接。
    /// </summary>
    public Uri PreviewUrl { get; }

    /// <summary>
    ///     获取素材文件名。
    /// </summary>
    public string FileName { get; }

    /// <summary>
    ///     获取素材的上传时间。上传结果使用本机收到完成回执的时间估算，查询结果使用平台记录。
    /// </summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    ///     获取素材的到期时间。上传结果按上传时间和有效期窗口估算；再次成功引用后，到期时间可能顺延。
    /// </summary>
    public DateTimeOffset ExpiresAt
    {
        get
        {
            lock (_timestampLock)
                return _expiresAt;
        }
    }

    /// <summary>
    ///     获取上传时间或到期时间是否包含 SDK 的估算值。
    /// </summary>
    public bool AreTimestampsEstimated
    {
        get
        {
            lock (_timestampLock)
                return _areTimestampsEstimated;
        }
    }

    internal ImageAsset(IQQBotClient client, string id, Uri url, string fileName, Uri previewUrl,
        TimeSpan timeToLive, DateTimeOffset createdAt, DateTimeOffset expiresAt, bool areTimestampsEstimated)
    {
        _client = client;
        Id = id;
        Url = url;
        FileName = fileName;
        PreviewUrl = previewUrl;
        TimeToLive = timeToLive;
        CreatedAt = createdAt;
        _expiresAt = expiresAt;
        _areTimestampsEstimated = areTimestampsEstimated;
    }

    internal void RecordReference(IQQBotClient client, DateTimeOffset timestamp)
    {
        if (!ReferenceEquals(client, _client)
            && (_client.CurrentUser is not { } owner || owner.Id != client.CurrentUser?.Id))
            return;

        DateTimeOffset expiresAt = timestamp + TimeToLive;
        lock (_timestampLock)
        {
            if (expiresAt <= _expiresAt)
                return;
            _expiresAt = expiresAt;
            _areTimestampsEstimated = true;
        }
    }

    /// <summary>
    ///     删除此素材并释放配额。已发送的消息保留图片，后续消息无法再使用此引用。
    /// </summary>
    /// <param name="options"> 发送请求时要使用的选项。 </param>
    public Task DeleteAsync(RequestOptions? options = null) => _client.DeleteImageAssetAsync(Id, options);

    private string DebuggerDisplay => $"{FileName} ({Id})";
}
