namespace QQBot.WebSocket;

/// <summary>
///     表示互动发生的场景。
/// </summary>
public enum InteractionScene
{
    /// <summary>
    ///     未知场景。
    /// </summary>
    Unknown = 0,

    /// <summary>
    ///     频道场景。
    /// </summary>
    Guild,

    /// <summary>
    ///     群聊场景。
    /// </summary>
    Group,

    /// <summary>
    ///     单聊场景。
    /// </summary>
    C2C
}
