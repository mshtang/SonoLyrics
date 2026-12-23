using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace SonoLyrics;

public static class AppleArtwork
{
    private record Response(Item[]? Results);
    private record Item(long TrackId, string? ArtistName, string? CollectionName, string? ArtworkUrl100);

    public static async Task<Uri?> FindAsync(HttpClient client, Track track, Uri artwork, CancellationToken token)
    {
        long id = 0;
        if (track.StableId?.StartsWith(AppleTrack.Prefix, StringComparison.Ordinal) == true)
            long.TryParse(track.StableId.AsSpan(AppleTrack.Prefix.Length), out id);

        // Library tracks have no public song ID. Only query Apple for Apple Music playback.
        if (id <= 0 && (artwork.AbsolutePath != "/getaa" ||
            !Regex.IsMatch(Uri.UnescapeDataString(artwork.Query), @"[?&]sid=204(&|$)") ||
            string.IsNullOrWhiteSpace(track.Artist) || string.IsNullOrWhiteSpace(track.Album))) return null;

        // A soundtrack may be credited to Various Artists rather than the singer.
        var term = Regex.Replace(track.Album, @" - (EP|Single)$", "");
        var query = id > 0 ? $"lookup?id={id}" :
            "search?entity=album&limit=10&term=" + Uri.EscapeDataString(term);
        foreach (var country in new[] { "de", "tw", "us" })
        {
            using var response = await client.GetAsync($"https://itunes.apple.com/{query}&country={country}", token);
            if (!response.IsSuccessStatusCode) continue;
            var data = await response.Content.ReadFromJsonAsync<Response>(token);
            var match = data?.Results?.FirstOrDefault(item => id > 0 ? item.TrackId == id :
                (string.Equals(item.ArtistName, track.Artist, StringComparison.OrdinalIgnoreCase) ||
                    item.ArtistName is "Various Artists" or "群星" or "Verschiedene Interpreten") &&
                string.Equals(item.CollectionName, track.Album, StringComparison.OrdinalIgnoreCase));
            if (Uri.TryCreate(match?.ArtworkUrl100, UriKind.Absolute, out var uri) &&
                uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
                uri.Host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase) &&
                uri.AbsolutePath.Contains("/100x100bb.", StringComparison.Ordinal))
                return new UriBuilder(uri) { Path = uri.AbsolutePath.Replace("/100x100bb.", "/1200x1200bb.") }.Uri;
        }
        return null;
    }

    // Compare the nine BGRA swatches with the original before replacing a cover.
    public static bool Similar(byte[] original, byte[] candidate)
    {
        if (original.Length != 36 || candidate.Length != 36) return false;
        int difference = 0;
        for (int i = 0; i < original.Length; i++)
            if (i % 4 != 3) difference += Math.Abs(original[i] - candidate[i]);
        return difference <= 27 * 12;
    }
}
