using System.Net.Http.Headers;
using System.Text;

namespace Portal.Tools;

/// <summary>Reads answers with a hard size cap, refusing early when Content-Length already says it is too big.</summary>
public static class CappedContent
{
    public const long DefaultJsonLimit = 4 * 1024 * 1024;

    public static async Task<string> ReadStringAsync(HttpContent content, CancellationToken ct, long maxBytes = DefaultJsonLimit)
    {
        using var buffer = new MemoryStream();
        await CopyAsync(content, buffer, ct, maxBytes).ConfigureAwait(false);
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>Copies at most <paramref name="maxBytes"/> into <paramref name="destination"/>; throws <see cref="ToolProtocolException"/> beyond.</summary>
    public static async Task<long> CopyAsync(HttpContent content, Stream destination, CancellationToken ct, long maxBytes, IProgress<long>? progress = null)
    {
        if (content.Headers.ContentLength is { } declared && declared > maxBytes)
            throw new ToolProtocolException(ToolErrorCodes.TooLarge, "The answer is too large.");
        await using var source = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var chunk = new byte[81920];
        long total = 0;
        int n;
        while ((n = await source.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            total += n;
            if (total > maxBytes) throw new ToolProtocolException(ToolErrorCodes.TooLarge, "The answer is too large.");
            await destination.WriteAsync(chunk.AsMemory(0, n), ct).ConfigureAwait(false);
            progress?.Report(total);
        }
        return total;
    }

    public static bool IsJson(HttpContentHeaders headers)
        => headers.ContentType is MediaTypeHeaderValue { MediaType: "application/json" };
}
