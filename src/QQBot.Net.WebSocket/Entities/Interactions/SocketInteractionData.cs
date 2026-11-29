using QQBot.API.Gateway;

namespace QQBot.WebSocket;

/// <summary>
///     表示互动事件携带的数据。
/// </summary>
public class SocketInteractionData
{
    /// <summary>
    ///     获取互动数据类型。
    /// </summary>
    public InteractionType Type { get; }

    /// <summary>
    ///     获取互动中已解析的数据。
    /// </summary>
    public SocketInteractionResolvedData Resolved { get; }

    internal SocketInteractionData(int type, InteractionResolvedData? resolved)
    {
        Type = (InteractionType)type;
        Resolved = new SocketInteractionResolvedData(resolved);
    }
}
