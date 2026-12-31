# SonoLyrics

在 Windows 桌面显示与 Sonos 同步的歌词。在 Sonos App 选歌后，可在 SonoLyrics 暂停、切歌、跳转和调节房间音量。应用会跟随手机和音箱上的操作。可在「设置 → 播放控制」关闭「允许控制 Sonos」，恢复只读模式。

**[下载 Windows x64 版本](https://github.com/mshtang/SonoLyrics/releases/latest)** · [快速开始](快速开始.md) · [版本记录](https://github.com/mshtang/SonoLyrics/releases) · [构建状态](https://github.com/mshtang/SonoLyrics/actions/workflows/release.yml)

**[正式版 v4.1.1](https://github.com/mshtang/SonoLyrics/releases/tag/v4.1.1)** · 收听电台时，点击房间旁的电台图标即可查看点歌说明。点歌面板会提示此时仅可选择「立即播放」。

| 普通模式 | 沉浸模式 |
| --- | --- |
| ![标准窗口中的双语歌词](evidence/synced.png) | ![沉浸模式下的逐字高亮](evidence/immersive.png) |

| [全屏模式](evidence/fullscreen.png) | [全屏无歌词](evidence/fullscreen-missing.png) |
| --- | --- |
| ![左侧封面与歌曲信息，右侧同步歌词](evidence/fullscreen.png) | ![无歌词时居中显示封面与歌曲信息](evidence/fullscreen-missing.png) |

![极简模式悬浮按钮](evidence/minimal-actions.png)

截图来自 WinUI 测试窗口，使用自制歌词和模拟封面。[放大后的歌词条](evidence/minimal-large.png)和[手动搜索入口](evidence/minimal-missing.png)展示了两种尺寸。截图只包含应用图层，桌面模糊和窗口圆角由系统合成。

## 开始使用

1. 在 Releases 的 Assets 中下载名称以 `win-x64.zip` 结尾的发行包，完整解压并运行 `SonoLyrics.exe`。升级前请退出旧版本，解压到新目录。
2. 电脑与音箱接入同一局域网，在左上角选择房间。
3. 在 Sonos App 播放歌曲。用齿轮菜单调整歌词来源、字号和翻译，或在[关于窗口](evidence/about.png)查看版本号。

适用于 Windows x64，目标为 Windows 10 2004 及以上。需要 [.NET 10 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) 和 [Windows App Runtime 2.7.2 x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads/)。发行包未签名，提供 SHA-256 校验文件。下载后可在 PowerShell 运行 `Get-FileHash .\SonoLyrics-4.1.1-win-x64.zip -Algorithm SHA256`，与对应的 `.sha256` 文件核对。

**v3.3.0 界面语言**　默认跟随 Windows 显示语言，中文系统显示简体中文，其他系统显示英文。在齿轮菜单的「界面语言（Language）」中可以随时切换，选择会保存在本机，不影响歌词、译文和歌曲信息。

**显示与搜索**　点击房间右侧的当前模式名称，切换普通、极简、沉浸和全屏模式。普通和沉浸模式的最小窗口尺寸为 400 × 500 DIP，随 Windows 显示缩放调整。搜索结果可以独立滚动，方便对照当前歌曲信息。

**极简模式**　按 F8 打开歌词条，点击右上角的调节按钮，在独立浮窗里实时调整背景和字体不透明度。勾选「动态背景」后，背景不透明度达到 80% 时，歌词条也会显示沉浸和全屏模式中的流动配色。

## 看歌词

- **调整歌词时间**　普通模式下，在歌词区顶部中央悬停 1 秒或直接轻点该处。沉浸模式下，鼠标移到顶部显示时间调整工具栏和退出按钮，移到底部显示播放控制栏。全屏模式下，时间调整工具栏随播放控制栏一起显示和隐藏。用减号提前、加号延后，单符号调 0.1 秒，双符号调 1 秒。调整按歌曲和歌词版本在本机保存。

- **同步显示**　订阅播放和分组变化，按时间戳切换歌词。通知不可用时自动轮询。逐字高亮和翻译取决于歌词源提供的数据。
- **选择版本**　默认先查网易云音乐，再查 LRCLIB。可启用 Apple Music，需在本机提供 Media User Token。遇到多个相近结果时有 10 秒选择时间，超时使用首选版本，也可[手动搜索](evidence/search.png)。
- **原文歌曲信息**　默认根据歌词原文识别中文、日语、韩语或其他语言。优先复用已匹配的歌名、歌手和专辑，必要时补查 iTunes 对应地区。其他语言、无歌词或无法确认版本时沿用 Sonos 信息。可在「歌词来源」关闭。
- **中文曲名匹配**　有 Apple Music 歌曲 ID 时，需要补齐中文信息才依次查询 iTunes 中国大陆、香港、台湾区。没有 ID 时，先用原歌名和歌手查网易云。未命中且有时长、歌名和歌手未同时包含中文时，再按香港、台湾、中国大陆的顺序用歌名和歌手搜索 iTunes。程序会核对专辑、时长和版本，将可用的中文信息转为简体并缓存，再查网易云。两种方式都无需令牌。
- **桌面显示**　支持置顶、专辑封面配色、[窄窗口](evidence/compact.png)和[外观设置](evidence/appearance.png)。滚动浏览后点“回到当前歌词”继续跟随。
- **已知限制**　时间精度取决于音箱读数、歌词版本和标注。分组变化、长时间自动续订及音画误差还需进一步实机验证。详见[验证记录](evidence/README.md)。

## 播放控制

普通模式底部有播放控制栏。单击或拖动进度条、双击有时间戳的歌词均可跳转。鼠标悬停在音量图标上可展开滑块，滚轮微调，单击静音。触摸音量图标可打开含静音按钮的面板。在支持的 Sonos 队列中，单击左侧随机按钮切换随机播放，悬停可选择关闭循环、单曲循环或列表循环。

沉浸模式将鼠标移到底部，全屏模式移动鼠标，极简模式悬停左侧可显示播放按钮。选择已分组的任一房间，播放操作对整组生效，音量和静音只影响所选房间。详见[播放控制和快捷键](快速开始.md#播放控制和快捷键)。

## 显示模式

| 模式 | 操作 |
| --- | --- |
| 普通 | 封面旁显示歌名和「歌手 · *专辑*」。缩小窗口时，置顶按钮和模式名称仍显示在工具栏上。 |
| 沉浸 · F9 | 鼠标移到顶部显示退出按钮，移开隐藏。单击歌词不会唤出按钮。 |
| 全屏 · F11 | 左侧 40% 显示封面和歌曲信息，右侧 60% 显示歌词，当前句垂直居中。没有歌词时歌曲信息在整屏居中。再次按 F11 或按 Esc 回到进入全屏前的模式。 |
| [极简 · F8](evidence/minimal.png) | 从普通模式进入无边框置顶歌词条。高度不超过 60 DIP 时只显示当前句。超过 60 DIP 时显示下一句预览，左侧有封面时随窗口缩放。拖动中间区域移动窗口，拖动四边或四角调整大小，字号自动适配。鼠标移到右侧 30% 显示外观设置、返回和退出应用按钮。按 F8、Esc 或双击歌词条返回普通模式。 |

触屏轻点可在沉浸、全屏和极简模式下显示操作按钮，5 秒后隐藏。极简模式记住位置和大小，默认 760 × 80 DIP，宽度从 360 DIP 到工作区的 90%，高度为 40–160 DIP。背景不透明度可调范围为 1%–100%，默认 35%。字体不透明度可调范围为 10%–100%，默认 100%。

未找到歌词时，点击「手动搜索」可直接回到普通模式的搜索面板。来源明确标记为纯音乐时只显示曲目信息。

## 构建和运行

在 Windows x64 安装 Git、.NET 10 SDK 后，使用 PowerShell 7 在项目根目录运行以下命令。首次构建需要访问 GitHub 和 NuGet。运行时要求见快速开始。

~~~powershell
./bootstrap.ps1
dotnet run --project Desktop -c Release --no-build
~~~

运行 `./package.ps1` 构建、测试并生成 `artifacts/SonoLyrics-<版本>-win-x64.zip`。脚本会检查程序版本并解压逐文件比对。

## 添加界面语言

1. 复制 `Desktop/Resources/Strings.resx` 为 `Strings.<语言标记>.resx`，例如 `Strings.de.resx`。英文是默认回退语言。翻译时保留键名、格式占位符和有意义的空格，`NativeName` 填写语言自称，例如 `Deutsch`。暂未翻译的条目可删除，空字符串会显示为空白。
2. 在 `Desktop/Localization/LocalizationService.cs` 的 `Supported` 中加入同一语言标记。设置菜单会自动列出该语言，打包脚本会收录对应的资源程序集。界面语言独立于歌词和歌曲信息。
3. 构建下方的 LayoutCheck 测试版本，在 PowerShell 中设置 `$env:LAYOUT_LANGUAGE = 'de'` 后运行它，检查菜单、窄窗口、极简模式和对话框。测试结束后用 `Remove-Item Env:LAYOUT_LANGUAGE` 清除当前终端的测试设置。

## 发布

推送到 `main` 或手动运行 Windows release 只构建和验证。发布新版本时，更新 [Directory.Build.props](Directory.Build.props) 中的版本，添加 `releases/v<版本>.md`，提交到 main 并确认构建成功。然后在相同提交创建并推送对应的 Git 标签，例如 `v1.0.0`。标签必须与项目版本一致。

GitHub Actions 会重新构建、校验并发布 ZIP 和 SHA-256 文件。带预发布后缀的版本（如 `v1.1.0-beta.1`）会标为 Pre-release。工作流不会覆盖已发布版本的附件。

## 只读诊断

运行 `dotnet run --project Probe -- --controls Office` 可检查指定房间的分组状态、可用播放操作、播放模式、音量和静音。将 Office 替换为实际房间名。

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
- 运行 dotnet build Desktop -p:LayoutCheck=true 并打开 Debug 目录的 SonoLyrics.exe，自制文本验证模式会在可执行文件旁生成同步歌词、关于窗口等界面截图，随后退出。普通构建不包含这条路径。
- 只运行一个 SonoLyrics 窗口时执行 ./measure.ps1，持续 30 分钟按分钟记录进程 CPU、工作集、私有内存和句柄数。结果写入 evidence/resources.csv。
- [第三方声明](THIRD-PARTY.md) 和 [回归记录](evidence/README.md) 列出已验证范围和仍需硬件测量的项目。
- 运行 dotnet run --project Probe -c Release --no-build -- --netease-smoke 验证网易云音乐固定曲目的搜索、歌词解析与译文匹配。测试不会输出歌词。
- 运行 `dotnet run --project Probe -c Release -- --cn-no-id`，用临时缓存验证《关键词》《全世界失眠》《空港曲》《爱不单行》在没有歌曲 ID 时的网易云匹配、同步歌词和重建会话后的零请求读取。
- 运行 `dotnet run --project Probe -- --cache` 在临时目录验证《芬兰距离》首次播放、重建会话和仅保留映射时的在线请求次数。在命令末尾追加房间序号（如 `--cache 4`），可只读使用该房间的当前曲目复测首次加载和重建会话。设置中的 **缓存管理** 可清理歌词、高清封面和匹配记录，详见[快速开始](快速开始.md#缓存管理)。
- 运行 `dotnet run --project Probe -- --cn` 在线验证《芬兰距离》和《真人真事》。运行 `dotnet run --project Probe` 查看房间序号，再用 `dotnet run --project Probe -- --apple 4` 只读检查指定房间的当前歌曲，需将 4 换成实际序号。探测会显示歌曲 ID 和歌词行数。
