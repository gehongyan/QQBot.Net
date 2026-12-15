namespace QQBot.WebSocket;

/// <summary>
///     当网关客户端被请求重新连接时引发的异常。
/// </summary>
public class GatewayReconnectException : Exception
{
    /// <summary>
    ///     初始化一个带有重新连接消息的 <see cref="GatewayReconnectException" /> 类的新实例。
    /// </summary>
    /// <param name="message"> 包含要求客户端重新连接原因的消息。 </param>
    public GatewayReconnectException(string message)
        : base(message)
    {
    }
}

internal static class GatewayCloseCode
{
    internal static bool IsNonRetryable(int? closeCode) =>
        closeCode is 4001 or 4002 or 4010 or 4011 or 4012 or 4013 or 4014 or 4914 or 4915;

    internal static bool RequiresIdentify(int? closeCode) =>
        closeCode is 4001 or 4002 or 4004 or 4006 or 4007 or 4009
            or 4010 or 4011 or 4012 or 4013 or 4014
            or (>= 4900 and <= 4915);
}
