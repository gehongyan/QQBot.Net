---
uid: Guides.QuickReference.Message.MaterialManagement
title: 素材管理
---

# 素材管理

## 上传图片

使用机器人客户端上传 PNG、JPEG、GIF 或 WebP 图片（单张最多 10 MB），再将返回的素材引用写入原生 Markdown：

```csharp
ImageAsset image = await client.UploadImageAssetAsync("chart.png");
MarkdownText markdown = new MarkdownTextBuilder()
    .AppendImage(image, "行情图", new System.Drawing.Size(800, 400))
    .Build();
await channel.SendMessageAsync(markdown: markdown);
```

从流上传时使用 `UploadImageAssetAsync(stream, "chart.png")`，调用方负责释放流。
同一机器人的多条消息可以复用素材。每次成功发送引用后，有效期按 `TimeToLive` 顺延。
上传结果以本机收到完成回执的 UTC 时间作为 `CreatedAt` 的估算值，再加上回执中的有效期得到 `ExpiresAt`。
此时 `AreTimestampsEstimated` 为 `true`。`Url` 是 Markdown 图片引用。如需平台返回的完整字符串，读取 `image.Url.OriginalString`。
`PreviewUrl` 只适合临时预览。

使用 `AppendImage(image, ...)` 时，发送成功后，SDK 会用消息回执时间加上素材有效期，
更新传入实例的 `ExpiresAt`，并将 `AreTimestampsEstimated` 设为 `true`。
直接拼接 URL 或在其他进程发送时，可通过查询获取平台记录的到期时间。

## 查询有效素材

`GetImageAssetsAsync` 按上传时间倒序分页返回有效素材。使用 `Flatten()` 可以逐个处理素材。
每个素材包含文件名、引用、预览链接，以及平台记录的 `CreatedAt` 和 `ExpiresAt`。
此时 `AreTimestampsEstimated` 为 `false`。列表不返回滑动窗口，`TimeToLive` 使用官方规定的 90 天。

```csharp
await foreach (ImageAsset asset in client.GetImageAssetsAsync().Flatten())
    Console.WriteLine($"{asset.FileName}: {asset.Url.OriginalString}");
```

## 删除素材

一次性图片可以在消息发送成功后显式删除：

```csharp
ImageAsset image = await client.UploadImageAssetAsync("chart.png");
MarkdownText markdown = new MarkdownTextBuilder().AppendImage(image, "行情图").Build();
await channel.SendMessageAsync(markdown: markdown);
await image.DeleteAsync();
```

查询得到的素材同样支持 `DeleteAsync()`。持有素材 ID 时可以直接调用
`client.DeleteImageAssetAsync(imageId)`。删除后配额释放，该引用立即失效；已发送消息中的图片保留。

参见[腾讯素材管理文档]。

[腾讯素材管理文档]: https://bot.q.qq.com/wiki/develop/api-v2/server-inter/message/material-management.html
