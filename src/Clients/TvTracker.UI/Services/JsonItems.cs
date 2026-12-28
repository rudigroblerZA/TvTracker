using System.Text;
using System.Text.Json;

namespace TvTracker.UI.Services;

/// <summary>
/// The items of a JSON export, read one at a time, so a long history takes no more memory than its longest item: those of
/// the array the file is, or of the lists traktexport wraps in an object ({"history": [...], "watched": [...], ...}).
/// Whatever else the object holds is passed over.
/// </summary>
internal sealed class JsonItems
{
    private static readonly HashSet<string> Lists = ["history", "watched", "watched_shows", "watchlist", "shows", "episodes"];

    private readonly Stream content;
    private readonly int maxItemBytes;

    // What has been read and not yet taken is buffer[start..end].
    private byte[] buffer = new byte[64 * 1024];
    private int start;
    private int end;
    private bool readAll;
    private JsonReaderState state;

    private bool inList;
    private bool listIsNext;

    private JsonItems(Stream content, int maxItemBytes) => (this.content, this.maxItemBytes) = (content, maxItemBytes);

    /// <summary>
    /// Each item is good until the next is asked for.
    /// </summary>
    /// <exception cref="JsonException">The file isn't JSON.</exception>
    /// <exception cref="HistoryImportTooLargeException">An item is longer than <paramref name="maxItemBytes"/>.</exception>
    public static IEnumerable<JsonElement> Read(Stream content, int maxItemBytes)
    {
        var items = new JsonItems(content, maxItemBytes);
        items.Fill();
        if (items.buffer.AsSpan(0, items.end).StartsWith(Encoding.UTF8.Preamble))
        {
            items.start = Encoding.UTF8.Preamble.Length;
        }
        while (items.Next() is { } item)
        {
            using (item)
            {
                yield return item.RootElement;
            }
        }
    }

    private JsonDocument? Next()
    {
        while (true)
        {
            if (Take() is { } item)
            {
                return item;
            }
            // Having it all, the reader throws at a file that stops half way, so this is the proper end.
            if (readAll)
            {
                return null;
            }
            Fill();
        }
    }

    /// <summary>
    /// The next item, or null when what is in the buffer runs out first.
    /// </summary>
    private JsonDocument? Take()
    {
        var from = start;
        var reader = new Utf8JsonReader(buffer.AsSpan(start, end - start), readAll, state);
        while (true)
        {
            // Read by a copy: a token may be the start of an item that isn't all here, to be read again from its start.
            var ahead = reader;
            if (!ahead.Read())
            {
                return null;
            }
            JsonDocument? item = null;
            if (!inList)
            {
                var (depth, token) = (ahead.CurrentDepth, ahead.TokenType);
                inList = token == JsonTokenType.StartArray && (depth == 0 || (depth == 1 && listIsNext));
                listIsNext = token == JsonTokenType.PropertyName && depth == 1 && Lists.Contains(ahead.GetString()!);
            }
            else if (ahead.TokenType == JsonTokenType.EndArray)
            {
                inList = false;
            }
            else if (!JsonDocument.TryParseValue(ref ahead, out item))
            {
                return null;
            }
            reader = ahead;
            (start, state) = (from + (int)reader.BytesConsumed, reader.CurrentState);
            if (item is not null)
            {
                return item;
            }
        }
    }

    /// <summary>
    /// Reads on until the buffer is full or the file ends, with room made first: a buffer with an unfinished item from
    /// end to end is doubled.
    /// </summary>
    private void Fill()
    {
        var left = end - start;
        var into = buffer;
        if (left == buffer.Length)
        {
            if (buffer.Length >= maxItemBytes)
            {
                throw new HistoryImportTooLargeException("That JSON file has an item too long to be a viewing history.");
            }
            into = new byte[(int)Math.Min(buffer.Length * 2L, maxItemBytes)];
        }
        Buffer.BlockCopy(buffer, start, into, 0, left);
        (buffer, start) = (into, 0);
        end = left + content.ReadAtLeast(buffer.AsSpan(left), buffer.Length - left, throwOnEndOfStream: false);
        readAll = end < buffer.Length;
    }
}
