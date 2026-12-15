using System.Diagnostics;
using QQBot;
using QQBot.WebSocket;

try
{
    Console.WriteLine("QQBot.Net 富媒体上传实测");
    Console.WriteLine("AppSecret 会以隐藏输入方式读取，不会写入文件或输出到控制台。");
    Console.WriteLine();

    Console.Write("AppId: ");
    if (!int.TryParse(Console.ReadLine(), out int appId))
        throw new InvalidOperationException("AppId 必须是整数。");

    Console.Write("AppSecret: ");
    string appSecret = ReadSecret();
    if (string.IsNullOrWhiteSpace(appSecret))
        throw new InvalidOperationException("AppSecret 不能为空。");

    Console.Write("环境 [P=正式，S=沙箱，默认 P]: ");
    AccessEnvironment environment = Console.ReadLine()?.Trim().Equals("S", StringComparison.OrdinalIgnoreCase) == true
        ? AccessEnvironment.Sandbox
        : AccessEnvironment.Production;

    Console.Write("目标群 OpenID（Guid 格式）: ");
    if (!Guid.TryParse(Console.ReadLine()?.Trim(), out Guid targetGroupId))
        throw new InvalidOperationException("群 OpenID 必须是 QQBot.Net 使用的 Guid 格式。");

    Console.Write("本地文件路径: ");
    string filePath = (Console.ReadLine() ?? string.Empty).Trim().Trim('"');
    if (!File.Exists(filePath))
        throw new FileNotFoundException("找不到指定的本地文件。", filePath);

    Console.Write("媒体类型 [Image/Video/Audio/File，默认 Image]: ");
    string? typeText = Console.ReadLine()?.Trim();
    AttachmentType attachmentType = string.IsNullOrEmpty(typeText)
        ? AttachmentType.Image
        : Enum.TryParse(typeText, true, out AttachmentType parsedType) && Enum.IsDefined(parsedType)
            ? parsedType
            : throw new InvalidOperationException("媒体类型只能是 Image、Video、Audio 或 File。");

    Console.Write("上传完成后把附件发回群里？[y/N]: ");
    bool sendResult = Console.ReadLine()?.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) == true;

    FileInfo fileInfo = new(filePath);
    Console.WriteLine();
    Console.WriteLine($"目标群：{targetGroupId}");
    Console.WriteLine($"文件：{fileInfo.FullName} ({UploadFormatting.FormatBytes(fileInfo.Length)})");
    Console.WriteLine($"类型：{attachmentType}");
    Console.WriteLine("连接成功后，在目标群 @机器人 并发送 upload-test。");
    Console.WriteLine();

    using QQBotSocketClient client = new(new QQBotSocketConfig
    {
        AccessEnvironment = environment,
        GatewayIntents = GatewayIntents.GroupAndC2CEvent,
        StartupCacheFetchMode = StartupCacheFetchMode.Lazy,
        StartupCacheFetchData = StartupCacheFetchData.None,
        LogLevel = LogSeverity.Info
    });

    client.Log += log =>
    {
        Console.WriteLine(log.ToString());
        return Task.CompletedTask;
    };

    TaskCompletionSource<bool> completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int testStarted = 0;
    client.MessageReceived += async message =>
    {
        if (message.Source != MessageSource.User
            || message.Channel is not SocketGroupChannel groupChannel
            || groupChannel.Id != targetGroupId
            || !message.Content.Contains("upload-test", StringComparison.OrdinalIgnoreCase)
            || Interlocked.CompareExchange(ref testStarted, 1, 0) != 0)
        {
            return;
        }

        try
        {
            Console.WriteLine($"收到目标群测试指令，开始上传。群 ID：{groupChannel.Id}");
            Stopwatch uploadTimer = Stopwatch.StartNew();
            MediaUploadResult result = await groupChannel.UploadMediaAsync(
                MediaUploadSource.FromFile(filePath, attachmentType),
                new ConsoleUploadProgress());
            uploadTimer.Stop();

            double seconds = Math.Max(uploadTimer.Elapsed.TotalSeconds, 0.001);
            double mebibytesPerSecond = fileInfo.Length / 1024d / 1024d / seconds;
            Console.WriteLine();
            Console.WriteLine("上传完成");
            Console.WriteLine($"耗时：{uploadTimer.Elapsed:c}");
            Console.WriteLine($"文件大小：{UploadFormatting.FormatBytes(fileInfo.Length)}");
            Console.WriteLine($"平均吞吐：{mebibytesPerSecond:F2} MiB/s");

            if (sendResult)
            {
                Stopwatch sendTimer = Stopwatch.StartNew();
                await groupChannel.SendMessageAsync(
                    content: "富媒体上传测试完成。",
                    attachment: result.Attachment,
                    passiveSource: message);
                sendTimer.Stop();
                Console.WriteLine($"附件回发完成，耗时：{sendTimer.Elapsed:c}");
            }
            else
            {
                Console.WriteLine("按启动前的选择，本次只上传素材，没有向群里发送消息。");
            }

            completed.TrySetResult(true);
        }
        catch (Exception exception)
        {
            Console.WriteLine($"上传测试失败：{exception}");
            completed.TrySetResult(false);
        }
    };

    bool connectionStartAttempted = false;
    try
    {
        await client.LoginAsync(appId, TokenType.AppSecret, appSecret);
        connectionStartAttempted = true;
        await client.StartAsync();
        return await completed.Task ? 0 : 1;
    }
    finally
    {
        if (connectionStartAttempted)
            await client.StopAsync();
    }
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static string ReadSecret()
{
    if (Console.IsInputRedirected)
        return Console.ReadLine() ?? string.Empty;

    List<char> characters = [];
    while (true)
    {
        ConsoleKeyInfo key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return new string(characters.ToArray());
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            if (characters.Count > 0)
            {
                characters.RemoveAt(characters.Count - 1);
                Console.Write("\b \b");
            }
            continue;
        }

        if (!char.IsControl(key.KeyChar))
        {
            characters.Add(key.KeyChar);
            Console.Write('*');
        }
    }
}

sealed class ConsoleUploadProgress : IProgress<MediaUploadProgress>
{
    private readonly object _sync = new();

    public void Report(MediaUploadProgress value)
    {
        double percent = value.TotalBytes == 0
            ? 100
            : value.ConfirmedBytes * 100d / value.TotalBytes;

        lock (_sync)
        {
            Console.WriteLine(
                $"进度：{percent:F1}% | {value.ConfirmedPartCount}/{value.TotalPartCount} 分片 | " +
                $"{UploadFormatting.FormatBytes(value.ConfirmedBytes)}/{UploadFormatting.FormatBytes(value.TotalBytes)}");
        }
    }
}

static class UploadFormatting
{
    public static string FormatBytes(long value) => value switch
    {
        < 1024 => $"{value} B",
        < 1024 * 1024 => $"{value / 1024d:F2} KiB",
        _ => $"{value / 1024d / 1024d:F2} MiB"
    };
}
