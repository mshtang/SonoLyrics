using OpenPhonos.UPnP;
using OpenPhonos.Sonos;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SonoLyrics;

public enum QueueAction { Now, Next, Last }
public enum QueueResult { Done, Unsupported, NoAccount, AddedOnly }

internal static class AppleQueue
{
    public static (uint Index, bool AsNext) Placement(QueueAction action, uint current) => action switch
    {
        QueueAction.Now or QueueAction.Next => (checked(current + 1), true),
        QueueAction.Last => (0, false),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    public static string? Serial(string? uri)
    {
        if (uri == null || !Regex.IsMatch(uri, @"^x-sonos[^?]*\?.*\bsid=204(?:&|$)")) return null;
        var match = Regex.Match(uri, @"[?&]sn=(\d+)(?:&|$)");
        return match.Success ? match.Groups[1].Value : null;
    }

    public static IEnumerable<XElement> Items(string xml) =>
        XElement.Parse(xml).Elements().Where(e => e.Name.LocalName == "item");

    public static string? Field(XElement item, string name) =>
        item.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

    public static IEnumerable<(string Serial, string Descriptor)> Accounts(string favorites)
    {
        foreach (var item in Items(favorites))
        {
            if (Serial(Field(item, "res")) is not { } sn || Field(item, "resMD") is not { } metadata) continue;
            XElement? nested;
            try { nested = Items(metadata).FirstOrDefault(); }
            catch (System.Xml.XmlException) { continue; }
            if (nested != null && Field(nested, "desc") is { } desc && desc.StartsWith("SA_RINCON52231_"))
                yield return (sn, desc);
        }
    }

    public static (string Uri, string Metadata) Entry(CatalogSong song, string serial, string? descriptor)
    {
        if (song.TrackId <= 0) throw new ArgumentOutOfRangeException(nameof(song));
        var id = $"song%3a{song.TrackId}";
        var uri = $"x-sonos-http:{id}.mp4?sid=204&flags=8232&sn={serial}";
        XNamespace didl = "urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        XNamespace upnp = "urn:schemas-upnp-org:metadata-1-0/upnp/";
        var xml = new XElement(didl + "DIDL-Lite", new XAttribute(XNamespace.Xmlns + "dc", dc),
            new XAttribute(XNamespace.Xmlns + "upnp", upnp),
            new XElement(didl + "item", new XAttribute("id", "10032028" + id),
                new XAttribute("parentID", "-1"), new XAttribute("restricted", "true"),
                new XElement(dc + "title", song.TrackName), new XElement(dc + "creator", song.ArtistName),
                new XElement(upnp + "album", song.CollectionName),
                new XElement(upnp + "class", "object.item.audioItem.musicTrack"),
                descriptor == null ? null : new XElement(didl + "desc", new XAttribute("id", "cdudn"),
                    new XAttribute("nameSpace", "urn:schemas-rinconnetworks-com:metadata-1-0/"), descriptor)));
        return (uri, xml.ToString(SaveOptions.DisableFormatting));
    }
}

internal interface IQueuePlayer
{
    Task<string> Source();
    Task VerifyGroup();
    Task<(string Uri, uint Track)> Position();
    Task<string> QueueItems();
    Task<string?> Favorites();
    Task<uint> Add(string uri, string metadata, uint index, bool next);
    Task Switch(string uri);
    Task Seek(uint track);
    Task Play();
}

public sealed partial class SonosSource
{
    private sealed class QueuePlayer(Player player, Func<Task> verify) : IQueuePlayer
    {
        public Task VerifyGroup() => verify();
        public async Task<string> Source() => (await player.AVTransport.GetMediaInfo(0).Required()).CurrentURI;
        public async Task<(string, uint)> Position()
        {
            var position = await player.AVTransport.GetPositionInfo(0).Required();
            return (position.TrackURI, position.Track);
        }
        public async Task<string> QueueItems() =>
            (await player.ContentDirectory.Browse("Q:0", "BrowseDirectChildren", "*", 0, 100, "").Required()).Result;
        public async Task<string?> Favorites()
        {
            var result = await player.ContentDirectory.Browse("FV:2", "BrowseDirectChildren", "*", 0, 100, "");
            return result.Error == null ? result.Result : null;
        }
        public async Task<uint> Add(string uri, string metadata, uint index, bool next) =>
            (await player.AVTransport.AddURIToQueue(0, uri, metadata, index, next).Required()).FirstTrackNumberEnqueued;
        public Task Switch(string uri) => player.AVTransport.SetAVTransportURI(0, uri, "").Required();
        public Task Seek(uint track) => player.AVTransport.Seek(0, "TRACK_NR", track.ToString()).Required();
        public Task Play() => player.AVTransport.Play(0, "1").Required();
    }

    public Task<QueueResult> QueueAsync(ControlState expected, CatalogSong song, QueueAction action,
        CancellationToken token, string? confirmedRadio = null)
    {
        token.ThrowIfCancellationRequested();
        if (!ReadControls || Controls?.RoomId != expected.RoomId || Controls.Group != expected.Group)
            throw new InvalidOperationException();
        var player = new QueuePlayer(players[expected.Group.Coordinator], () => VerifyGroupAsync(expected, token));
        return QueueAsync(player, expected.Group.Coordinator, song, action, token, confirmedRadio);
    }

    internal static async Task<QueueResult> QueueAsync(IQueuePlayer player, string coordinator, CatalogSong song,
        QueueAction action, CancellationToken token, string? confirmedRadio)
    {
        token.ThrowIfCancellationRequested();
        var source = await player.Source();
        var kind = ClassifySource(source, coordinator);
        var radio = kind == PlaybackSource.Radio;
        // Consent is valid only for the station that was shown in the dialog.
        if (radio ? action != QueueAction.Now || source != confirmedRadio
                  : kind != PlaybackSource.Queue || confirmedRadio != null)
            return QueueResult.Unsupported;

        var serial = radio ? null : AppleQueue.Serial((await player.Position()).Uri);
        if (serial == null)
        {
            var items = await player.QueueItems();
            if (!string.IsNullOrEmpty(items))
                serial = AppleQueue.Items(items).Select(i => AppleQueue.Serial(AppleQueue.Field(i, "res")))
                    .OfType<string>().Distinct().Take(2).ToArray() is [var only] ? only : null;
        }
        var favorites = await player.Favorites();
        var accounts = !string.IsNullOrEmpty(favorites)
            ? AppleQueue.Accounts(favorites).DistinctBy(a => a.Serial).ToArray() : [];
        if (serial == null && accounts.Length == 1) serial = accounts[0].Serial;
        if (serial == null) return QueueResult.NoAccount;
        var entry = AppleQueue.Entry(song, serial, accounts.FirstOrDefault(a => a.Serial == serial).Descriptor);

        async Task<bool> StillPlaying(string uri)
        {
            token.ThrowIfCancellationRequested();
            await player.VerifyGroup();
            var current = await player.Source();
            token.ThrowIfCancellationRequested();
            return current == uri;
        }

        // Append while radio is active. Only interrupt it after Sonos accepts the song.
        var (index, next) = radio || action == QueueAction.Last
            ? (0u, false) : AppleQueue.Placement(action, (await player.Position()).Track);
        if (!await StillPlaying(source)) return QueueResult.Unsupported;
        var added = await player.Add(entry.Uri, entry.Metadata, index, next);
        if (action != QueueAction.Now) return QueueResult.Done;
        try
        {
            if (added == 0 || !await StillPlaying(source)) return QueueResult.AddedOnly;
            if (radio)
            {
                source = $"x-rincon-queue:{coordinator}#0";
                await player.Switch(source);
                if (!await StillPlaying(source)) return QueueResult.AddedOnly;
            }
            await player.Seek(added);
            token.ThrowIfCancellationRequested();
            await player.Play();
            return QueueResult.Done;
        }
        catch (Exception) { return QueueResult.AddedOnly; }
    }
}
