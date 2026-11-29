namespace QQBot.WebSocket;

/// <summary>
///     表示互动发生的聊天类型。
/// </summary>
public enum InteractionChatType
{
    /// <summary>
    ///     频道场景。
    /// </summary>
    Guild = 0,

    /// <summary>
    ///     群聊场景。
    /// </summary>
    Group = 1,

    /// <summary>
    ///     单聊场景。
    /// </summary>
    C2C = 2
}
