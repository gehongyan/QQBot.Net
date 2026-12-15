# 富媒体上传实测程序

此程序用于在真实 QQ Bot 环境中验证 QQBot.Net 的群聊富媒体上传。它会连接网关，等待指定群内一条包含 `upload-test` 的 @机器人 消息，然后上传指定的本地文件并输出耗时、吞吐和确认分片进度。

## 运行

在仓库根目录执行：

```sh
dotnet run --project tests/MediaUploadManual/MediaUploadManual.csproj
```

按提示输入 AppId、AppSecret、环境、群 OpenID、文件路径和媒体类型。AppSecret 在交互终端中会隐藏输入。正式环境选择 `P`，沙箱选择 `S`。

程序启动并连接成功后，在目标群 @机器人 并发送 `upload-test`。机器人应用需已启用群消息事件并加入该群。默认只上传，不向群发送附件；若启动前选择 `y`，上传成功后会把附件被动回复到触发测试的消息。

## 编译

```sh
dotnet publish tests/MediaUploadManual/MediaUploadManual.csproj \
  --configuration Release \
  --output artifacts/MediaUploadManual
```

发布目录中的 `QQBot.Net.Upload.Manual.dll` 可通过 `dotnet artifacts/MediaUploadManual/QQBot.Net.Upload.Manual.dll` 启动。
