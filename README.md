# SonoLyrics 开发验证版

WinUI 3 置顶歌词窗口，跟随所选 Sonos 房间或协调器。请先阅读 [简体中文快速开始](快速开始.md)。详细记录见 [MVP 计划](SonoLyrics-MVP-Plan.md) 和 [验证记录](evidence/README.md)。

![同步歌词示例，使用自制文本](evidence/synced.png)

## 歌词来源

右上角齿轮可选择 Apple Music、网易云音乐或 LRCLIB 的查询优先级。网易云音乐默认开启。Apple Music 需要用户在本机输入 Media User Token，可选择按 Windows 账户加密保存。详见[设置说明](快速开始.md)。

![歌词来源设置](evidence/sources.png)

## 选择歌词

自动匹配会按来源优先级查找，遇到多个相近结果时给出 10 秒选择时间，超时后使用排名第一的版本。点击放大镜可以跨来源搜索和手动选用歌词。详见[版本选择](快速开始.md)。

[倒计时示例](evidence/choice.png) · [手动搜索示例](evidence/search.png)

## 下载与自动发布

[最新 Windows x64 版本](https://github.com/mshtang/SonoLyrics/releases/latest) · [构建记录](https://github.com/mshtang/SonoLyrics/actions/workflows/release.yml)

每次推送到 main，GitHub Actions 会运行 package.ps1 构建、测试并校验压缩包。成功后发布 build-序号 对应的 GitHub Release，包含 ZIP 和 SHA-256 校验文件。也可在 Actions 中对 main 手动运行 Windows release。重新运行同一次构建会更新对应版本的附件。

## 构建和运行

在 Windows x64 安装 Git、.NET 10 SDK 后，使用 PowerShell 7 在项目根目录运行以下命令。首次构建需要访问 GitHub 和 NuGet。运行时要求见快速开始。

~~~powershell
./bootstrap.ps1
dotnet run --project Desktop -c Release --no-build
~~~

打包运行 ./package.ps1，生成 artifacts/SonoLyrics-win-x64-preview.zip 并解压逐文件比对。应用只在本机运行，不需要服务端。

## 只读诊断

~~~powershell
dotnet run --project Probe -c Release --no-build
~~~

上述诊断命令在家庭局域网发现房间，箭头指向协调器编号。编号只在本次发现中有效，房间变化时重新核对。以下命令以第 1 个房间为例，连续采样 60 秒。

~~~powershell
dotnet run --project Probe -c Release --no-build -- 1 60 > sample.jsonl
~~~

房间名只显示在标准错误流，避免将其合并到样本。标准输出为逐行 JSON，时间以毫秒计。请用 Sonos App 控制播放。可在采样期间暂停、恢复、跳转和切歌，按 Ctrl+C 退出。未发现设备时检查网络隔离、网卡和应用局域网权限，保持防火墙开启。

以下独立检查只向 LRCLIB 查询固定曲目 Coldplay《Yellow》，控制台仅显示匹配等级和行数。房间诊断不触发在线歌词搜索。

~~~powershell
dotnet run --project Probe -c Release --no-build -- --lyrics-smoke
~~~

## 复测

- 运行 dotnet test Tests -c Release 测试模拟数据和脱敏实机回放。
- 运行 dotnet run --project Probe -c Release --no-build -- --providers 对固定的 5 首歌曲测试 LRCLIB，并以固定歌曲检查 QQ 和网易云的搜索可用性。
- 运行 dotnet build Desktop -p:LayoutCheck=true 并打开 Debug 目录的 SonoLyrics.exe，自制文本验证模式会在可执行文件旁生成 synced、compact、plain、offline、choice、search 和 sources 七张 PNG，随后退出。普通构建不包含这条路径。
- 只运行一个 SonoLyrics 窗口时执行 ./measure.ps1，持续 30 分钟按分钟记录进程 CPU、工作集、私有内存和句柄数。结果写入 evidence/resources.csv。
- [第三方声明](THIRD-PARTY.md) 和 [回归记录](evidence/README.md) 列出已验证范围和仍需硬件测量的项目。
- 运行 dotnet run --project Probe -c Release --no-build -- --netease-smoke 验证网易云音乐固定曲目的搜索、歌词解析与译文匹配。测试不会输出歌词。
