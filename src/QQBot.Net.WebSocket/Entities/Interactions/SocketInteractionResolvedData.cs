using QQBot.API.Gateway;

namespace QQBot.WebSocket;

/// <summary>
///     表示互动事件中已解析的数据。
/// </summary>
public class SocketInteractionResolvedData
{
    /// <summary>
    ///     获取发送按钮时设置的回调数据。
    /// </summary>
    public string? ButtonData { get; }

    /// <summary>
    ///     获取被点击按钮的 ID。
    /// </summary>
    public string? ButtonId { get; }

    /// <summary>
    ///     获取触发互动的频道用户 ID；仅频道场景提供。
    /// </summary>
    public string? UserId { get; }

    /// <summary>
    ///     获取快捷菜单功能 ID；仅自定义菜单提供。
    /// </summary>
    public string? FeatureId { get; }

    /// <summary>
    ///     获取互动关联的消息 ID。
    /// </summary>
    public string? MessageId { get; }

    internal SocketInteractionResolvedData(InteractionResolvedData? model)
    {
        ButtonData = model?.ButtonData;
        ButtonId = model?.ButtonId;
        UserId = model?.UserId;
        FeatureId = model?.FeatureId;
        MessageId = model?.MessageId;
    }
}
