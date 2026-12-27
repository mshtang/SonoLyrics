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

public sealed partial class SonosSource
{
    public async Task<QueueResult> QueueAsync(ControlState expected, CatalogSong song, QueueAction action,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReadControls || Controls?.RoomId != expected.RoomId || Controls.Group != expected.Group)
            throw new InvalidOperationException();
        var player = players[expected.Group.Coordinator];
        var transport = player.AVTransport;
        var media = await transport.GetMediaInfo(0).Required();
        if (media.CurrentURI != $"x-rincon-queue:{player.UniqueName}#0") return QueueResult.Unsupported;

        // Account numbers are household-specific. Prefer the active track, never guess between accounts.
        var position = await transport.GetPositionInfo(0).Required();
        var serial = AppleQueue.Serial(position.TrackURI);
        if (serial == null && media.NrTracks > 0)
        {
            var queue = await player.ContentDirectory.Browse("Q:0", "BrowseDirectChildren", "*", 0, 100, "").Required();
            serial = AppleQueue.Items(queue.Result).Select(i => AppleQueue.Serial(AppleQueue.Field(i, "res")))
                .OfType<string>().Distinct().Take(2).ToArray() is [var only] ? only : null;
        }
        var favorites = await player.ContentDirectory.Browse("FV:2", "BrowseDirectChildren", "*", 0, 100, "");
        var accounts = favorites.Error == null && !string.IsNullOrEmpty(favorites.Result)
            ? AppleQueue.Accounts(favorites.Result).DistinctBy(a => a.Serial).ToArray() : [];
        if (serial == null && accounts.Length == 1) serial = accounts[0].Serial;
        if (serial == null) return QueueResult.NoAccount;
        var entry = AppleQueue.Entry(song, serial, accounts.FirstOrDefault(a => a.Serial == serial).Descriptor);

        await VerifyGroupAsync(expected, token);
        if ((await transport.GetMediaInfo(0).Required()).CurrentURI != media.CurrentURI) return QueueResult.Unsupported;
        var (index, next) = AppleQueue.Placement(action, action == QueueAction.Last
            ? 0 : (await transport.GetPositionInfo(0).Required()).Track);
        token.ThrowIfCancellationRequested();
        var added = await transport.AddURIToQueue(0, entry.Uri, entry.Metadata, index, next).Required();
        if (action != QueueAction.Now) return QueueResult.Done;
        try
        {
            // Use the actual slot returned by Sonos and preserve shuffle/repeat.
            await VerifyGroupAsync(expected, token);
            if (added.FirstTrackNumberEnqueued == 0 ||
                (await transport.GetMediaInfo(0).Required()).CurrentURI != media.CurrentURI)
                return QueueResult.AddedOnly;
            token.ThrowIfCancellationRequested();
            await transport.Seek(0, "TRACK_NR", added.FirstTrackNumberEnqueued.ToString()).Required();
            token.ThrowIfCancellationRequested();
            await transport.Play(0, "1").Required();
            return QueueResult.Done;
        }
        catch (Exception) { return QueueResult.AddedOnly; }
    }
}
