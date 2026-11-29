namespace QQBot.WebSocket;

/// <summary>
///     表示互动类型。
/// </summary>
public enum InteractionType
{
    /// <summary>
    ///     未知互动类型。
    /// </summary>
    Unknown = 0,

    /// <summary>
    ///     消息按钮互动。
    /// </summary>
    MessageButton = 11,

    /// <summary>
    ///     单聊快捷菜单互动。
    /// </summary>
    PrivateChatMenu = 12
}
