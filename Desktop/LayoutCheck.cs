#if LAYOUT_CHECK
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SonoLyrics;

// Separate test build. No discovery, account data, provider calls or settings writes.
public sealed partial class MainWindow
{
    private async Task CaptureLayouts()
    {
        AppWindow.Resize(new(480, 580));
        Pin.IsChecked = presenter.IsAlwaysOnTop = true;
        Rooms.PlaceholderText = "示例房间";
        Song.Text = "海边的信";
        Find.IsEnabled = true;
        Artist.Text = "示例歌手";
        Time.Text = "1:08 / 3:12";
        Progress.Value = 35;
        State.Text = "正在播放  ·  同步歌词  ·  模拟";
        snapshot = new(new("1","示例房间","1"), null, Transport.Playing, 68000, 0);
        ShowLyrics(new(Status.Synced, "模拟", [
            new(0, "A green light on the pier", "栈桥亮着一盏绿灯"),
            new(12000, "I fold a little boat", "我折了一艘小船"),
            new(40000, "The tide carries my letter past the last house on the bay", "潮水带着我的信，经过海湾边最后一间小屋"),
            new(67000, "Wait for me at dawn", "请在黎明等我"),
            new(72000, "Where the boats come home", "在渔船归来的地方"),
            new(91000, "I will bring the morning", "我会带来清晨")
        ]));
        highlighted = 3;
        StyleLine(3, true);
        await Task.Delay(500);
        Center(false);
        await Capture("synced");
        var song = new Track("海边的信 (Live)", "示例歌手", "海岸音乐会", 192000);
        snapshot = snapshot with { Track = song };
        Candidate[] candidates = [
            new("网易云音乐", "1", song, _ => throw new NotSupportedException()),
            new("网易云音乐", "2", song with { Album = "海岸音乐会 · 现场版", DurationMs = 193000 },
                _ => throw new NotSupportedException())
        ];
        ShowChoice(new MatchChoice(candidates));
        await Capture("choice");
        ClosePicker();
        OpenSearch(this, new Microsoft.UI.Xaml.RoutedEventArgs());
        PresentResults(new SearchResults(0, [candidates[0], candidates[1] with { Source = "LRCLIB" }], false));
        await Capture("search");
        ClosePicker();
        var fixture = Guid.NewGuid().ToString();
        var encrypted = await Protect(fixture);
        if (encrypted == fixture || await Unprotect(encrypted) != fixture)
            throw new InvalidOperationException("Local protection round trip failed");
        sources = new(Apple: true);
        await ShowSourcesAsync();
        AppWindow.Resize(new(326, 390));
        await Task.Delay(300);
        highlighted = 2;
        StyleLine(3, false);
        StyleLine(2, true);
        Center(false);
        await Capture("compact");
        State.Text = "正在播放  ·  纯文本  ·  模拟";
        ShowLyrics(new(Status.Plain, Text: "一只船越过了灯塔\n一封信还在路上\n\n海浪推着早班的渡轮\n从窗前缓缓经过"));
        await Capture("plain");
        ShowLyrics(null);
        Find.IsEnabled = false;
        State.Text = Message.Text = "断线重连中…";
        await Capture("offline");
        Close();
    }

    private async Task Capture(string name, Microsoft.UI.Xaml.UIElement? element = null)
    {
        await Task.Delay(400);
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element ?? Root);
        var pixels = await bitmap.GetPixelsAsync();
        using var buffer = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, buffer);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
        await encoder.FlushAsync();
        buffer.Seek(0);
        using var output = File.Create(Path.Combine(AppContext.BaseDirectory, name + ".png"));
        await buffer.AsStreamForRead().CopyToAsync(output);
    }
}
#endif
