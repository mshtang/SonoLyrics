# SonoLyrics 第三方声明

发行包的声明文件位于 notices 目录。来源服务的歌词内容不随软件分发。

| 组件 | 版本和来源 | 说明 |
|---|---|---|
| OpenPhonos.Sonos、OpenPhonos.UPnP | [cc5ee47](https://github.com/amp64/openphonos/tree/cc5ee47d4aa2dba953ab3c964295e3778d33f0a1) | MIT，© 2024 Andy Pennell。未修改上游源码。 |
| Lyricify.Lyrics.Helper | [0.2.1](https://www.nuget.org/packages/Lyricify.Lyrics.Helper/0.2.1)，XY Wang | Apache-2.0。随包 README 致谢 LyricParser (MIT) 和 163MusicLyrics (Apache-2.0)。 |
| CommunityToolkit.Mvvm | 8.4.2 | MIT 和第三方声明 |
| Vortice.Direct3D11、DirectX、DXGI、D3DCompiler 和 Vortice.Mathematics | 3.9.0，Mathematics 2.1.0 | MIT，© Amer Koleci and Contributors |
| SharpGen.Runtime、SharpGen.Runtime.COM | 2.4.2-beta | MIT，© Alexandre Mutel、Jeremy Koritzinsky、Amer Koleci |
| Newtonsoft.Json | 13.0.3 | MIT |
| SharpZipLib | 1.4.2 | MIT，© 2000–2022 SharpZipLib Contributors |
| Microsoft.Extensions.*.Abstractions | 9.0.9 | MIT |
| Microsoft.WindowsAppSDK、Windows SDK 投影及随包运行库 | 2.7.2 及其依赖 | Microsoft 许可与第三方声明。包括 WebView2、Windows AI MachineLearning 的间接依赖，应用没有 AI 翻译功能。 |
| Microsoft.Graphics.Win2D | 1.3.2 | Microsoft 许可，用于歌词远景实时 GPU 高斯模糊。 |

发行包中的 ChineseConverter.dll 由 SonoLyrics 的 ChineseConverter 项目编译，调用 Windows 的 LCMapStringEx 繁简转换功能以兼容 Lyricify。发行包不包含 CHTCHSConv 的二进制文件。

在线搜索使用 [LRCLIB API](https://lrclib.net/docs) 和 Lyricify.Lyrics.Helper 的网易云音乐与 Apple Music 接口。歌词及翻译的权利属于各自权利人。未启用 QQ 音乐内容获取。Harmoni 和 Lyricify 客户端仅作为设计参考，没有打包其客户端。
