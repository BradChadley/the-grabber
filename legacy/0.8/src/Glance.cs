using System.Text.Json;

namespace Grabber;

/// <summary>
/// What a site tells anyone about a link in a blink: the title, who made it, a picture. Only YouTube and Vimeo, by the
/// lookups they offer for pages that show a video. It is asked signed out and beside the real read, never instead of it:
/// whatever does not come (a private video, a site that is slow) is simply not shown early.
/// </summary>
public sealed record Glance(string Key, string Ask, string Picture, bool List)
{
    /// <summary>The lookup for a link, or null when there is none for it.</summary>
    public static Glance? For(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return null;
        string host = uri.Host.ToLowerInvariant();
        foreach (string lead in (string[])["www.", "m.", "music."]) if (host.StartsWith(lead, StringComparison.Ordinal)) { host = host[lead.Length..]; break; }
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        if (host is "youtube.com" or "youtu.be" or "youtube-nocookie.com")
        {
            string? id = host == "youtu.be" ? parts[0] : parts[0] is "shorts" or "live" or "embed" && parts.Length > 1 ? parts[1] : parts[0] == "watch" ? Value(uri, "v") : null;
            if (id is { Length: 11 } && Plain(id)) return new("Youtube-" + id, YouTube + Uri.EscapeDataString("https://www.youtube.com/watch?v=" + id), $"https://i.ytimg.com/vi/{id}/hqdefault.jpg", false);
            if (host != "youtu.be" && parts[0] == "playlist" && Value(uri, "list") is { Length: > 10 and < 80 } list && Plain(list))
                return new("", YouTube + Uri.EscapeDataString("https://www.youtube.com/playlist?list=" + list), "", true);
        }
        if (host == "vimeo.com" && parts.Length is 1 or 2 && parts[0] is { Length: > 5 and < 13 } number && number.All(char.IsAsciiDigit) && (parts.Length == 1 || Plain(parts[1])))
            return new("Vimeo-" + number, "https://vimeo.com/api/oembed.json?url=" + Uri.EscapeDataString("https://vimeo.com/" + string.Join('/', parts)), "", false);
        return null;
    }

    private const string YouTube = "https://www.youtube.com/oembed?format=json&url=";
    private static bool Plain(string id) => id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static string? Value(Uri uri, string name)
    {
        foreach (string pair in uri.Query.TrimStart('?').Split('&')) if (pair.StartsWith(name + "=", StringComparison.Ordinal)) return pair[(name.Length + 1)..];
        return null;
    }

    /// <summary>The title, who made it and the picture's address. All empty when the site did not say.</summary>
    public async Task<(string Title, string By, string Picture)> AskAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            using var answer = await Net.Bare.GetAsync(Ask, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (!answer.IsSuccessStatusCode) return ("", "", "");
            await answer.Content.LoadIntoBufferAsync(1 << 18, limit.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(await answer.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return ("", "", "");
            string Say(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            string picture = Say("thumbnail_url");
            // A picture is only ever fetched from the site's own picture servers.
            bool own = Uri.TryCreate(picture, UriKind.Absolute, out var at) && at.Scheme == "https" && (at.Host.EndsWith(".ytimg.com", StringComparison.Ordinal) || at.Host.EndsWith(".vimeocdn.com", StringComparison.Ordinal));
            return (Say("title"), Say("author_name"), own ? picture : "");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidOperationException) { return ("", "", ""); }
    }
}
