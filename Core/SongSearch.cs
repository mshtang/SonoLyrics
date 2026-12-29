using System.Net.Http.Json;

namespace SonoLyrics;

public sealed record CatalogSong(long TrackId, string TrackName, string ArtistName,
    string? CollectionName, int? TrackTimeMillis, string Kind = "song", bool? IsStreamable = null,
    string? ArtworkUrl100 = null)
{
    public Track Details => new(TrackName, ArtistName, CollectionName ?? "", TrackTimeMillis);

    public Uri? ArtworkUri =>
        Uri.TryCreate(ArtworkUrl100, UriKind.Absolute, out var uri) &&
        uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase)
            ? uri : null;
}

public static class SongSearch
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };
    private sealed record Response(CatalogSong[] Results);

    public static async Task<CatalogSong[]> SearchAsync(string keywords, string country,
        CancellationToken token, HttpClient? client = null)
    {
        if (string.IsNullOrWhiteSpace(keywords)) return [];
        var uri = "https://itunes.apple.com/search?media=music&entity=song&limit=20" +
            $"&country={Uri.EscapeDataString(country)}&term={Uri.EscapeDataString(keywords.Trim())}";
        var response = await (client ?? Client).GetFromJsonAsync<Response>(uri, token);
        if (response?.Results == null) throw new InvalidDataException();
        return response.Results.Where(x => x is { Kind: "song", TrackId: > 0, IsStreamable: not false }
                && !string.IsNullOrWhiteSpace(x.TrackName) && !string.IsNullOrWhiteSpace(x.ArtistName))
            .DistinctBy(x => x.TrackId).Take(20).ToArray();
    }
}
