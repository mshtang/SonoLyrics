# SonoLyrics 开发验证版

当前可运行只读命令行诊断和独立测试。桌面窗口尚未接入。详细记录见 [MVP 计划](SonoLyrics-MVP-Plan.md) 和 [验证记录](evidence/README.md)。

在 Windows x64 安装 Git、.NET 10 SDK 后，使用 PowerShell 在项目根目录运行以下命令。首次构建需要访问 GitHub 和 NuGet。

~~~powershell
./bootstrap.ps1
dotnet run --project Probe -c Release --no-build
~~~

第一条命令检出指定版本的 OpenPhonos、构建并运行测试。第二条在家庭局域网发现房间，箭头指向协调器编号。编号只在本次发现中有效，房间变化时重新核对。以下命令以第 1 个房间为例，连续采样 60 秒。

~~~powershell
dotnet run --project Probe -c Release --no-build -- 1 60 > sample.jsonl
~~~

房间名只显示在标准错误流，避免将其合并到样本。标准输出为逐行 JSON，时间以毫秒计。请用 Sonos App 控制播放。可在采样期间暂停、恢复、跳转和切歌，按 Ctrl+C 退出。未发现设备时检查网络隔离、网卡和应用局域网权限，保持防火墙开启。

以下独立检查只向 LRCLIB 查询固定曲目 Coldplay《Yellow》，控制台仅显示匹配等级和行数。房间诊断不触发在线歌词搜索。

~~~powershell
dotnet run --project Probe -c Release --no-build -- --lyrics-smoke
~~~
