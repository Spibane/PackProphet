namespace PackProphet.State;

using System.IO.Compression;
using System.Text.Json;

/// <summary>
/// What a shared chase list link carries: who wants it, what the list is called, and the wanted
/// printings — nothing about what the owner already has. A chase list is a want-list, not a
/// collection: the person opening the link needs to know what to offer, not what the owner's
/// shelf looks like, and a bare want-list is both smaller and more private than a full
/// collection would be.
/// </summary>
/// <param name="OwnerName">What the owner calls this collection. Their label, not their identity.</param>
/// <param name="InGameName">
/// What to search for in the game, when the owner has set one. Without it a shared list tells you
/// exactly what someone wants and gives you no way to send it — the collection name is whatever
/// they called a save slot. Optional with a default so links made before this field decode.
/// </param>
public sealed record SharedChaseList(
    string OwnerName,
    string ListName,
    Dictionary<string, int> Wanted,
    string? InGameName = null);

/// <summary>
/// Packs a chase list into a URL-safe string and back, entirely client-side.
///
/// There is no server to host a short link behind, so the whole payload has to travel in the
/// link itself. A chase list is a handful to a few dozen entries, which keeps the link short even
/// uncompressed, but it still deflates and base64url-encodes the same way a larger payload would
/// so the format has one code path regardless of size.
/// </summary>
public static class ChaseListCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private const int MaxInflated = 256 * 1024;

    public static string Encode(string ownerName, ChaseList list, string? inGameName = null)
    {
        var shared = new SharedChaseList(ownerName, list.Name, list.Wanted, inGameName);
        var json = JsonSerializer.SerializeToUtf8Bytes(shared, JsonOptions);

        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(json);

        return ToBase64Url(output.ToArray());
    }

    /// <summary>Null for anything that does not decode — a hand-edited or truncated link, most likely.</summary>
    public static SharedChaseList? TryDecode(string? code)
    {
        if (string.IsNullOrEmpty(code)) return null;

        try
        {
            using var input = new MemoryStream(FromBase64Url(code));
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();

            // Capped: a link is a few KB, and a crafted one can inflate a thousandfold.
            var chunk = new byte[8192];
            int n;
            while ((n = deflate.Read(chunk)) > 0)
            {
                if (output.Length + n > MaxInflated) return null;
                output.Write(chunk, 0, n);
            }

            // The serializer leaves a missing field null whatever the C# type says, and the share
            // page reads all three.
            return JsonSerializer.Deserialize<SharedChaseList>(output.ToArray(), JsonOptions) is
                { Wanted: not null } list
                ? list with { OwnerName = list.OwnerName ?? "", ListName = list.ListName ?? "" }
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        var pad = s.Length % 4;
        if (pad != 0) s = s.PadRight(s.Length + (4 - pad), '=');
        return Convert.FromBase64String(s);
    }
}
