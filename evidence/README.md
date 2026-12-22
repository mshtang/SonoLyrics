# 验证记录

## 2026-12-23 · 四种显示模式

- Windows x64 Debug 布局验证使用模拟封面、歌词和时间轴。全屏截图为 2560 × 1440，检查了三列宽度、无歌词时跨列居中、全屏返回沉浸以及普通窗口和最大化状态恢复。
- 极简模式验证了逐字高亮、长句缩放和平移动画创建、宽度记忆、置顶状态恢复。比较悬浮按钮显示前后歌词相对根元素的坐标，结果相同。参见[隐藏按钮](minimal.png)和[显示按钮](minimal-actions.png)。
- 触摸显示和超时逻辑通过直接调用与模拟到期验证。未在物理触屏上操作，未逐档实测 125%、150%、200% 缩放，也未进行本轮 Sonos 播放或分组验收。
- 33 项单元测试通过。Release 构建成功，OpenPhonos 有 4 条未使用变量警告。

## 2026-12-22 · 事件订阅和整秒校准

单房间，用户在 Sonos 控制端操作，Probe 仅读取。用 `dotnet run --project Probe -- --events 4 100` 复查，房间编号需以当次发现结果为准。播放与分组两类初始回调均到达后，探针每 10 秒校验一次，收到回调立即读取。

- 观察到 37 秒处暂停和恢复。前跳后，定时校验先读到 84 秒，约 150 ms 后收到通知。后跳时，通知触发的查询读到 69 秒，此前一次校验为 95 秒。没有测量操作到回调的延迟。
- 单独运行 24 秒，第一次读到 129 秒，约 839 ms 后估算出 130 秒边界。接下来的两次定期校验分别读到 140 和 150 秒，本地预测分别比整秒读数多 184 和 223 ms。该差值不能用于估算相对实际声音的同步误差。
- 未在本轮执行分组、长时间自动续订、断网或音画同步录制。WinUI 布局测试使用模拟歌词。

## 2026-12-21

## T01 构建

Windows 10.0.26300 win-x64，.NET SDK 10.0.201，运行时 10.0.5，SDK MSBuild 18.3.0。未找到独立 msbuild 命令。已安装 x64 Windows App Runtime 1.8 和 2.7.2 等。未验证 WinUI XAML 工具链，Windows App SDK 和 CommunityToolkit.Mvvm 的项目引用留到 T06。

- [OpenPhonos](https://github.com/amp64/openphonos/tree/cc5ee47d4aa2dba953ab3c964295e3778d33f0a1) 的 UPnP 和 Sonos 项目以源码引用，MIT，© 2024 Andy Pennell。保留 vendor/openphonos/LICENSE。按实际接口使用 Player.AVTransport、Group.VisiblePlayers 和 GetZoneGroupStateAsync。上游文档示例中的 AVTransport1 并非属性名。
- [Lyricify.Lyrics.Helper 0.2.1](https://www.nuget.org/packages/Lyricify.Lyrics.Helper/0.2.1) 的 nuspec 指向 77e7acbcabb14502924fa1d74fa9d8a3a928c59f，Apache-2.0，标记需要接受许可。核对的仓库文档版本 3fc579b029c24a1f54ebb2fd002ee3624c85c7e7 较新。发布包含 README，未见独立 LICENSE、NOTICE 或 docs 目录。README 致谢 LyricParser (MIT) 和 163MusicLyrics (Apache-2.0)。发布前补齐许可和第三方声明。已编译并调用包内 Api.Search、CompareHelper.CompareTrack、ParseHelper.ParseLyrics。
- 上游直接依赖包括 System.Text.Json 9.0.9、Microsoft.Extensions.Logging.Abstractions 9.0.9、CHTCHSConv 1.0.0、Newtonsoft.Json 13.0.3、SharpZipLib 1.4.2。测试工具版本见 Tests/Tests.csproj。
- 重现命令见根目录 README。首次构建上游有 4 个未使用变量警告。采样中重建曾因 Probe.exe 被占用失败，退出采样后构建和测试通过。最终结果见 build.txt。

## T02 实机

单房间，当前四个可见房间各自为协调器。前三次独立进程发现耗时 3399、3440、3303 ms，不代表桌面应用冷启动。音箱型号及播放服务未从元数据独立确认。所有文件只含运行内编号、时间、状态和字段存在标记。

| 样本 | 观察 |
|---|---|
| playback.ndjson | 41 次，首末相隔 60397 ms，位置 21000 → 81000 ms。平均间隔约 1510 ms，最小观测步长 1000 ms。两次串行读取共 12–17 ms。标题、歌手、专辑、URI 全部存在。 |
| actions.ndjson | 28734–45318 ms 暂停，位置保持 123000。48351 ms 恢复播放。51419 ms 位置从 126000 跳至 173000，54392 ms 返回 PLAYING。缺操作端时间戳，无法计算用户操作到正确位置的延迟。 |
| hold.ndjson | 61 次暂停采样均为 208000 ms。没有观察到切歌。 |

以上长样本在抽取共享适配器之前录制。抽取后增加拓扑检查，另测 3 秒，三次读取 29、22、27 ms，位置均为 208000 ms。未验证分组成员、换歌、中外文曲目覆盖和后跳。重测时按 README 采样并同步记录操作时刻。

## T03–T05

Tests/PlaybackTests.cs 回放第一段实机样本。选房恢复、重组、断线退避、换歌清空和 A → B → A 用模拟源验证。每次 PollAsync 串行读取，调用方按 DelayMs 调度。上游请求不支持中途取消，需等当前调用退出。曲目键在没有可靠服务 ID 时使用元数据组合。

| 歌词来源 | 结果与限制 |
|---|---|
| LRCLIB | 独立在线探测 Yellow / Coldplay / Parachutes，时长 266 秒。仅按标题和歌手搜索未匹配，加入专辑后 Perfect，解析 49 行。未保存歌词。未核实内容再分发和缓存条件，仅作显式探测。 |
| QQ 音乐、网易云音乐 | 未接入，使用条件、可用性和翻译待核实。 |

Tests/LyricsTests.cs 使用自制夹具测试中文、版本过滤、纯文本、翻译保留、超时回退、缓存修复和过期响应。缓存默认关闭，仅对明确允许的提供者启用。未把设备播放信息用于在线测试。

Tests/PlaybackTests.cs 的模拟时钟以 50 ms 步长检查 101、501、17001 ms 的行边界，实测模拟偏差均为 49 ms。重复时间戳选最后一行。断线后最多推算两个采样周期。未测声音与窗口高亮的实机误差。

## T04 来源复测

运行 dotnet run --project Probe -- --providers，见 providers.txt。固定曲目首次查询，4/5 返回同步歌词，其中两首中文。Shape of You 返回不可用。耗时只包括请求、匹配和解析，不代表首屏时延。LRCLIB [公开接口说明](https://lrclib.net/docs) 允许匿名查询。仅启用该源，按需查询歌名、歌手和专辑，不落盘、不打包歌词。使用可取消的 HTTP 请求，保留 Lyricify 的模型、评分和解析。双语同时间戳按汉字行与非汉字行配对，混合语言仍可能判断不准。QQ 音乐和网易云仅通过固定歌曲搜索连通性测试，歌词使用条件未确认，因此禁用。

## 2026-12-21 · Apple Music 与网易云音乐

- 参考 [Lyricify 项目说明](https://github.com/WXRIW/Lyricify-App) 和 [Lyricify.Lyrics.Helper](https://github.com/WXRIW/Lyricify-Lyrics-Helper)。实际调用 NuGet 0.2.1 的 Apple Music 和网易云接口。先前仅测试搜索的结果保留在上文。
- 实机联网运行 Probe 的 --netease-smoke，固定曲目 Yellow / Coldplay / Parachutes。同步行 54，带翻译 40。没有记录歌词内容。
- Apple Music 的令牌仅在用户启用后由本机输入。使用自制 TTML 及模拟传输测试解析、凭据请求范围、来源排序和回退。未使用真实 Apple Music 令牌，未验证订阅和地区可用性。
- LayoutCheck 构建用随机字符串完成 Windows LOCAL=user 加密往返，生成 sources.png。窗口自动化无法激活第二个实例，未在用户的运行实例里操作。未使用真实账户或在测试中写入来源设置。

## 2026-12-21 · 匹配与选词

- 自动搜索逐个来源进行。标题先做简繁体、大小写、空白与标点归一化，保留 Live、Remix 等版本词。排序考虑歌手集合、专辑、节目期数和时长。不同语言且歌手名单完全不重合时，仅在双方都有多位歌手、节目与期数吻合、时长相差不超过 1.5 秒时使用合唱例外。未使用特定歌曲 ID 白名单。
- 同一来源候选与最高分相差不超过 5 分（满分 100）时显示选择列表，10 秒后选第一项。排序同分时优先已知有时间轴的结果，再比较时长差。搜索、等待选择与取词各自计时。
- 以好歌献给你 (Live) 的 317 秒样本查询，简体和繁体两种标题均自动命中网易云的 74 行同步歌词。手动查询好歌獻給你，当次网易云返回 30 项，LRCLIB 返回 20 项。手动选择网易云 1940770373 后得到 74 行，不保存歌词。
- Tests/SelectionTests.cs 覆盖真实 10 秒超时、主动选择、取消旧选择、切换会话、手动替换和未命中时保留原结果。choice.png 与 search.png 由 WinUI 布局测试生成，使用自制文本。未使用 Apple Music 真实账户。
