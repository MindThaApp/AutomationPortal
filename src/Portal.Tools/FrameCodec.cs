using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Portal.Tools;

/// <summary>Length-prefixed JSON frames: 4-byte little-endian length, then UTF-8 JSON. Oversized frames are refused.</summary>
public static class FrameCodec
{
    public static async Task WriteAsync(Stream stream, JsonNode message, CancellationToken ct, int maxBytes = PortalTools.MaxFrameBytes)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        if (body.Length > maxBytes) throw new ToolProtocolException(ToolErrorCodes.TooLarge, "The message is too large to send.");
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads one frame. Returns null when the peer closed the connection cleanly before a frame began.</summary>
    public static async Task<JsonElement?> ReadAsync(Stream stream, CancellationToken ct, int maxBytes = PortalTools.MaxFrameBytes)
    {
        var header = new byte[4];
        var got = await FillAsync(stream, header, ct).ConfigureAwait(false);
        if (got == 0) return null;
        if (got < 4) throw new ToolProtocolException(ToolErrorCodes.BadRequest, "The connection ended inside a message.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 0 || length > maxBytes) throw new ToolProtocolException(ToolErrorCodes.TooLarge, "The message is too large.");
        var body = new byte[length];
        if (await FillAsync(stream, body, ct).ConfigureAwait(false) < length)
            throw new ToolProtocolException(ToolErrorCodes.BadRequest, "The connection ended inside a message.");
        try
        {
            using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new ToolProtocolException(ToolErrorCodes.BadRequest, "A message must be a JSON object.");
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ToolProtocolException(ToolErrorCodes.BadRequest, "The message is not valid JSON.");
        }
    }

    private static async Task<int> FillAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}
