using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TvTracker.UI.Components;

namespace TvTracker.UI.Services;

/// <summary>
/// A show in an export, keyed by its IMDb or TheTVDB id when the export has one, else its normalised title.
/// </summary>
public sealed record ParsedShow(string Key, string? TvdbId, string Title, int? Year, string? ImdbId = null);

/// <param name="WatchedAtUtc">The watch's time; null when the export gives none (such a watch is marked at import time).</param>
public sealed record ParsedWatch(string ShowKey, int Season, int Episode, DateTimeOffset? WatchedAtUtc);

/// <param name="Status">"watching", "plan" or "stopped".</param>
public sealed record ParsedFollow(string ShowKey, string Status);

/// <param name="Stars">1 to 5, from IMDb's 1 to 10 (half, rounded up: a 7 is 4 stars).</param>
public sealed record ParsedRating(string ShowKey, int Stars);

/// <param name="Files">The files that were read, with what each gave.</param>
/// <param name="Skipped">Rows that couldn't be read (no show, no episode number, …).</param>
/// <param name="Earliest">The earliest dated watch, and <paramref name="Latest"/> the latest; <paramref name="Undated"/> counts the rest.</param>
/// <param name="Ratings">Shows rated in the export (IMDb's); none for the other formats.</param>
public sealed record ParsedHistory(string Source, Dictionary<string, ParsedShow> Shows, List<ParsedWatch> Watches, List<ParsedFollow> Follows,
    List<string> Files, int Skipped, DateTimeOffset? Earliest, DateTimeOffset? Latest, int Undated, List<ParsedRating> Ratings);

/// <summary>
/// How much of an export the parser will read before it gives up. An archive is small on the way in and may be anything
/// unpacked, so these are counted as the bytes and rows are read, never taken from what the archive says of itself.
/// </summary>
/// <param name="MaxEntries">Files in an archive, read or not.</param>
/// <param name="MaxEntryBytes">One file, unpacked.</param>
/// <param name="MaxTotalBytes">Every file read, unpacked, together.</param>
/// <param name="MaxRows">CSV rows and JSON items, over every file.</param>
/// <param name="MaxRowChars">One CSV row, separators and all.</param>
/// <param name="MaxFieldChars">One CSV field.</param>
/// <param name="MaxJsonEntryBytes">
/// One JSON file, unpacked. Less than <paramref name="MaxEntryBytes"/>: a CSV is read a row at a time, a JSON file is
/// parsed whole before any item is counted, and that takes several times its size in memory.
/// </param>
public sealed record HistoryImportLimits(int MaxEntries, long MaxEntryBytes, long MaxTotalBytes, int MaxRows, int MaxRowChars, int MaxFieldChars, long MaxJsonEntryBytes)
{
    /// <summary>
    /// Far above any real export (a heavy TV Time archive is a few hundred files and tens of megabytes unpacked), far below
    /// what would hurt the process that reads it.
    /// </summary>
    public static HistoryImportLimits Default { get; } = new(
        MaxEntries: 5_000,
        MaxEntryBytes: 64L * 1024 * 1024,
        MaxTotalBytes: 256L * 1024 * 1024,
        MaxRows: 2_000_000,
        MaxRowChars: 1_000_000,
        MaxFieldChars: 100_000,
        MaxJsonEntryBytes: 16L * 1024 * 1024);
}

/// <summary>
/// An export that is over one of <see cref="HistoryImportLimits"/>; its message is for the member. It is an
/// <see cref="IOException"/>, so code that already treats an unreadable file as one treats this as one too.
/// </summary>
public sealed class HistoryImportTooLargeException(string message) : IOException(message);

/// <summary>
/// Reads a viewing-history export into shows, watches and follows, for Bring your history. It takes the official TV Time
/// GDPR archive (<c>tracking-prod-records-v2.csv</c>, <c>followed_tv_show.csv</c>, the older <c>seen_episode.csv</c>), the
/// TV Time Out and TV Time Liberator CSVs (<c>series_tvdb_id</c>/<c>tvdb_id</c>, <c>season</c>, <c>episode</c>,
/// <c>watched_at</c>), Trakt's JSON (history items, or the watched list with <c>last_watched_at</c>), and any CSV with a show
/// title or TheTVDB id, a season, an episode and, ideally, a date; and IMDb's ratings and watchlist CSVs (<c>Const</c>,
/// <c>Title Type</c>, <c>Your Rating</c>), whose series become ratings and plans to watch. Columns are matched by name, loosely, since the exports
/// have changed names over the years (<c>s_no</c>, <c>season_number</c>, <c>episode_season_number</c>, <c>season</c>).
/// <list type="bullet">
/// <item><b>Times without a zone</b> ("2024-11-02 11:53:58", TV Time's) are read in the viewer's time zone, so a Tuesday
/// evening stays a Tuesday evening; times with a zone are kept as given.</item>
/// <item><b>One watch per episode:</b> the earliest time wins; rewatch rows count only when there's no first watch.</item>
/// <item><b>Movies are left out:</b> the catalog has none. So are IMDb's episode rows: they name the episode's own IMDb id,
/// not its show's or its number.</item>
/// </list>
/// Nothing is sent anywhere by this class: the page decides what to do with the result.
/// </summary>
public static partial class HistoryImportParser
{
    private static readonly string[] ShowIdColumns = ["series_tvdb_id", "show_tvdb_id", "s_id", "series_id", "tv_show_id", "show_id", "tvdb_show_id"];
    private static readonly string[] TitleColumns = ["series_name", "tv_show_name", "show_name", "show_title", "series_title", "show", "series", "title", "name"];
    private static readonly string[] SeasonColumns = ["s_no", "season_number", "episode_season_number", "season_no", "season"];
    private static readonly string[] EpisodeColumns = ["ep_no", "episode_number", "episode_no", "number", "episode"];
    private static readonly string[] DateColumns = ["watched_at", "watch_date", "last_watched_at", "created_at", "ts", "date", "timestamp"];
    private static readonly string[] YearColumns = ["year", "show_year", "first_aired", "premiered", "release_date"];

    /// <exception cref="HistoryImportTooLargeException">The export is over one of <paramref name="limits"/>.</exception>
    public static ParsedHistory Parse(Stream file, string fileName, TimeZoneInfo zone, HistoryImportLimits? limits = null)
    {
        limits ??= HistoryImportLimits.Default;
        var budget = new ReadBudget(limits);
        var shows = new Dictionary<string, ParsedShow>();
        // Each episode once: a first watch replaces a rewatch row, a rewatch row never replaces a first watch, and within a
        // kind the earliest time wins.
        var watches = new Dictionary<(string, int, int), (ParsedWatch Watch, bool Rewatch)>();
        var follows = new Dictionary<string, ParsedFollow>();
        var ratings = new Dictionary<string, ParsedRating>();
        var files = new List<string>();
        var skipped = 0;
        var source = "a CSV file";

        void ReadEntry(string name, Stream raw)
        {
            var lower = name.ToLowerInvariant();
            // A JSON file is held whole while it is parsed, so it is stopped sooner than a CSV, which is read a row at a time.
            var isJson = lower.EndsWith(".json", StringComparison.Ordinal);
            // Every byte the readers take is counted: an entry's declared length is the archive's word, not a fact.
            using var content = new CountedStream(raw, budget, isJson);
            var (w, f, n, kind) = isJson ? ReadJson(content) : lower.EndsWith(".csv", StringComparison.Ordinal) ? ReadCsv(content) : (0, 0, 0, null);
            if (w > 0 || f > 0)
            {
                files.Add(kind == "IMDb" ? $"{Path.GetFileName(name)}: {f} series" : $"{Path.GetFileName(name)}: {Format.Count(w, "watch", "watches")}, {Format.Count(f, "follow")}");
                source = kind ?? source;
            }
            skipped += n;
        }

        (int, int, int, string?) ReadJson(Stream content)
        {
            using var doc = JsonDocument.Parse(content);
            int w = 0, f = 0, n = 0;
            foreach (var item in Items(doc.RootElement))
            {
                budget.CountRow();
                // Trakt: {watched_at, type: "episode", episode: {season, number}, show: {title, year, ids: {tvdb}}}
                if (item.TryGetProperty("show", out var show) && show.ValueKind == JsonValueKind.Object)
                {
                    var key = AddShow(show.TryGetProperty("ids", out var ids) && ids.TryGetProperty("tvdb", out var tvdb) && tvdb.ValueKind == JsonValueKind.Number
                        ? tvdb.GetInt64().ToString(CultureInfo.InvariantCulture) : null,
                        show.TryGetProperty("title", out var t) ? t.GetString() : null,
                        show.TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number ? y.GetInt32() : null);
                    if (key is null) { n++; continue; }
                    if (item.TryGetProperty("episode", out var ep) && ep.ValueKind == JsonValueKind.Object)
                    {
                        var at = item.TryGetProperty("watched_at", out var wa) ? ParseDate(wa.GetString(), zone) : null;
                        if (AddWatch(key, Int(ep, "season"), Int(ep, "number"), at, first: true)) w++; else n++;
                    }
                    else if (item.TryGetProperty("seasons", out var seasons) && seasons.ValueKind == JsonValueKind.Array)
                    {
                        // Trakt's watched list: seasons[].episodes[] with last_watched_at.
                        foreach (var season in seasons.EnumerateArray())
                        {
                            var sn = Int(season, "number");
                            if (!season.TryGetProperty("episodes", out var eps)) continue;
                            foreach (var e in eps.EnumerateArray())
                            {
                                budget.CountRow();
                                var at = e.TryGetProperty("last_watched_at", out var lw) ? ParseDate(lw.GetString(), zone) : null;
                                if (AddWatch(key, sn, Int(e, "number"), at, first: true)) w++; else n++;
                            }
                        }
                    }
                    else if (item.TryGetProperty("listed_at", out _) || item.TryGetProperty("rank", out _))
                    {
                        follows[key] = new ParsedFollow(key, "plan");
                        f++;
                    }
                }
            }
            return (w, f, n, "Trakt");
        }

        (int, int, int, string?) ReadCsv(Stream content)
        {
            using var reader = new StreamReader(content, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var rows = Csv(reader, budget).GetEnumerator();
            if (!rows.MoveNext()) return (0, 0, 0, null);
            var header = rows.Current.Select(h => h.Trim().Trim('﻿').ToLowerInvariant()).ToList();
            int Col(params string[] names) => names.Select(n => header.IndexOf(n)).FirstOrDefault(i => i >= 0, -1);

            var idCol = Col(ShowIdColumns);
            // "tvdb_id" is the show's unless the file also has the show's id (TV Time Out's episode files: it's the episode's then).
            if (idCol < 0 && header.IndexOf("tvdb_id") is var tv and >= 0) idCol = tv;
            var titleCol = Col(TitleColumns);
            var seasonCol = Col(SeasonColumns);
            var episodeCol = Col(EpisodeColumns);
            var dateCol = Col(DateColumns);
            var yearCol = Col(YearColumns);
            var keyCol = header.IndexOf("key");
            var typeCol = header.IndexOf("type");
            var entityCol = header.IndexOf("entity_type");
            var watchedCol = header.IndexOf("is_watched");
            var statusCol = header.IndexOf("status");
            var followedCol = Col("is_followed", "followed");
            var laterCol = Col("is_for_later", "for_later", "is_watchlisted");
            var archivedCol = Col("is_archived", "archived", "is_stopped");
            var kind = header.Contains("s_no") || header.Contains("tv_show_name") || header.Contains("series_name") ? "TV Time"
                : header.Contains("series_tvdb_id") || header.Contains("is_watched") ? "TV Time Out"
                : null;
            if (header.Contains("const") && header.Contains("title type")) return ReadImdb(rows, header);
            if (idCol < 0 && titleCol < 0) return (0, 0, 0, null);

            int w = 0, f = 0, n = 0;
            while (rows.MoveNext())
            {
                var row = rows.Current;
                string? Cell(int i) => i >= 0 && i < row.Count ? row[i].Trim() : null;
                if (Cell(entityCol) is "movie" || Cell(typeCol) is "movie") continue;
                var key = AddShow(Cell(idCol), Cell(titleCol), YearOf(Cell(yearCol)));
                if (key is null) { n++; continue; }

                var rowKey = Cell(keyCol) ?? "";
                var type = Cell(typeCol) ?? "";
                // Per-show rows (TV Time's user-series-*, followed_tv_show.csv, TV Time Out's series files) give follows.
                var isShowRow = rowKey.StartsWith("user-series", StringComparison.Ordinal) || seasonCol < 0 || string.IsNullOrEmpty(Cell(seasonCol));
                if (isShowRow)
                {
                    var status = Status(Cell(statusCol), Cell(archivedCol), Cell(laterCol), Cell(followedCol), type, hasFollowFile: header.Contains("tv_show_name") || header.Contains("tv_show_id"));
                    if (status is not null) { follows[key] = new ParsedFollow(key, status); f++; }
                    continue;
                }
                if (rowKey.StartsWith("tracking-stats", StringComparison.Ordinal) || type is "towatch" or "follow" || type.StartsWith("count", StringComparison.Ordinal)) continue;
                if (watchedCol >= 0 && !True(Cell(watchedCol))) continue;
                var isRewatch = rowKey.StartsWith("rewatch", StringComparison.Ordinal) || type == "rewatch";
                var at = ParseDate(Cell(dateCol), zone);
                if (AddWatch(key, Int(Cell(seasonCol)), Int(Cell(episodeCol)), at, first: !isRewatch)) w++; else n++;
            }
            return (w, f, n, kind);
        }

        // IMDb's ratings.csv and watchlist.csv: one row per title. A series with a rating of yours is rated; a series on the
        // watchlist is planned. Counted as follows for the files list, as ratings are what the page reports.
        (int, int, int, string?) ReadImdb(IEnumerator<List<string>> rows, List<string> header)
        {
            int Col(string name) => header.IndexOf(name);
            int constCol = Col("const"), typeCol = Col("title type"), titleCol = Col("title"), yearCol = Col("year"), ratingCol = Col("your rating");
            var watchlist = header.Contains("position");
            int f = 0, n = 0;
            while (rows.MoveNext())
            {
                var row = rows.Current;
                string? Cell(int i) => i >= 0 && i < row.Count ? row[i].Trim() : null;
                var type = (Cell(typeCol) ?? "").Replace(" ", "").ToLowerInvariant();
                if (type is not ("tvseries" or "tvminiseries") || Cell(constCol) is not { } imdbId || !ImdbId().IsMatch(imdbId))
                {
                    n++;
                    continue;
                }
                var key = $"imdb:{imdbId}";
                if (!shows.ContainsKey(key))
                {
                    shows[key] = new ParsedShow(key, null, Cell(titleCol) ?? "", YearOf(Cell(yearCol)), imdbId);
                }
                if (Int(Cell(ratingCol)) is >= 1 and <= 10 and var rating)
                {
                    ratings[key] = new ParsedRating(key, (rating + 1) / 2);
                    f++;
                }
                else if (watchlist)
                {
                    follows[key] = new ParsedFollow(key, "plan");
                    f++;
                }
            }
            return (0, f, n, "IMDb");
        }

        string? AddShow(string? tvdbId, string? title, int? year)
        {
            tvdbId = tvdbId is { Length: > 0 } id && id.All(char.IsDigit) && id != "0" && id != "-1" ? id : null;
            var cleanTitle = title?.Trim();
            if (cleanTitle is { Length: > 0 } && TrailingYear().Match(cleanTitle) is { Success: true } m)
            {
                year ??= int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                cleanTitle = cleanTitle[..m.Index].Trim();
            }
            if (tvdbId is null && string.IsNullOrEmpty(cleanTitle)) return null;
            var key = tvdbId is not null ? $"tvdb:{tvdbId}" : $"title:{Normalise(cleanTitle!)}:{year}";
            if (!shows.TryGetValue(key, out var known) || (known.Title.Length == 0 && cleanTitle is { Length: > 0 }))
            {
                shows[key] = new ParsedShow(key, tvdbId, cleanTitle ?? known?.Title ?? "", year ?? known?.Year);
            }
            return key;
        }

        bool AddWatch(string key, int? season, int? episode, DateTimeOffset? at, bool first)
        {
            if (season is not { } s || episode is not { } e || e <= 0 || s < 0) return false;
            var id = (key, s, e);
            if (watches.TryGetValue(id, out var known))
            {
                if (known.Rewatch == !first)
                {
                    if (at is not null && (known.Watch.WatchedAtUtc is null || at < known.Watch.WatchedAtUtc)) watches[id] = (known.Watch with { WatchedAtUtc = at }, known.Rewatch);
                    return true;
                }
                if (!first) return true;
            }
            watches[id] = (new ParsedWatch(key, s, e, at), !first);
            return true;
        }

        var lowerName = fileName.ToLowerInvariant();
        if (lowerName.EndsWith(".zip", StringComparison.Ordinal))
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > limits.MaxEntries)
            {
                throw new HistoryImportTooLargeException($"That archive holds more than {limits.MaxEntries:N0} files.");
            }
            foreach (var entry in zip.Entries.Where(e => e.Length > 0 && !IsPrivate(e.Name)).OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                using var content = entry.Open();
                ReadEntry(entry.FullName, content);
            }
            if (source == "a CSV file") source = "a TV Time archive";
        }
        else
        {
            ReadEntry(fileName, file);
        }

        // A rated series has been watched, so IMDb's watchlist (in the same archive, in either order) doesn't plan it.
        foreach (var key in ratings.Keys.Where(k => follows.TryGetValue(k, out var f) && f.Status == "plan"))
        {
            follows.Remove(key);
        }

        var all = watches.Values.Select(v => v.Watch).OrderBy(w => w.WatchedAtUtc ?? DateTimeOffset.MaxValue).ToList();
        var used = all.Select(w => w.ShowKey).Concat(follows.Keys).Concat(ratings.Keys).ToHashSet();
        var dated = all.Where(w => w.WatchedAtUtc is not null).ToList();
        return new ParsedHistory(source, shows.Where(s => used.Contains(s.Key)).ToDictionary(s => s.Key, s => s.Value), all, follows.Values.ToList(),
            files, skipped, dated.FirstOrDefault()?.WatchedAtUtc, dated.LastOrDefault()?.WatchedAtUtc, all.Count - dated.Count, ratings.Values.ToList());
    }

    /// <summary>
    /// Account files in a TV Time archive that an importer has no business opening.
    /// </summary>
    private static bool IsPrivate(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.Contains("token") || lower.Contains("password") || lower.Contains("login") || lower.Contains("session") || lower.Contains("device")
            || lower.Contains("ip_") || lower.Contains("auth");
    }

    private static IEnumerable<JsonElement> Items(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray()) yield return item;
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            // traktexport wraps lists: {"history": [...], "watched": [...], "watchlist": [...]}
            foreach (var name in new[] { "history", "watched", "watched_shows", "watchlist", "shows", "episodes" })
            {
                if (root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in list.EnumerateArray()) yield return item;
                }
            }
        }
    }

    private static string? Status(string? status, string? archived, string? later, string? followed, string type, bool hasFollowFile)
    {
        if (True(archived) || status is "stopped" || status is "dropped") return "stopped";
        if (True(later) || status is "not_started_yet" || type is "towatch") return "plan";
        if (True(followed) || status is "continuing" or "up_to_date" || type is "follow" || hasFollowFile) return "watching";
        return null;
    }

    private static bool True(string? value) => value is "1" or "true" or "True" or "TRUE" or "yes";

    private static int? Int(string? value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    private static int? YearOf(string? value) =>
        value is { Length: >= 4 } && int.TryParse(value[..4], out var y) && y is > 1900 and < 2100 ? y : null;

    /// <summary>
    /// ISO with a zone as given; "yyyy-MM-dd HH:mm:ss" and "yyyy-MM-dd" in <paramref name="zone"/>; "0001-01-01" and blanks as none.
    /// </summary>
    internal static DateTimeOffset? ParseDate(string? value, TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith("0001", StringComparison.Ordinal)) return null;
        value = value.Trim();
        if (value.All(char.IsDigit) && long.TryParse(value, out var unix) && unix > 100_000_000)
        {
            return DateTimeOffset.FromUnixTimeSeconds(unix > 10_000_000_000 ? unix / 1000 : unix);
        }
        if (value.EndsWith('Z') || value[^6] is '+' or '-' && value[^3] == ':')
        {
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var withZone) ? withZone : null;
        }
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var naive))
        {
            // A bare date lands mid-day, so it keeps its day in any zone.
            if (naive.TimeOfDay == TimeSpan.Zero && value.Length <= 10) naive = naive.AddHours(12);
            var local = DateTime.SpecifyKind(naive, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }
        return null;
    }

    internal static string Normalise(string title) =>
        string.Join(' ', NotWord().Replace(title.Replace("&", " and ").ToLowerInvariant(), " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// A small RFC 4180 reader: quoted fields, doubled quotes, newlines inside quotes.
    /// </summary>
    private static IEnumerable<List<string>> Csv(TextReader reader, ReadBudget budget)
    {
        var limits = budget.Limits;
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var rowChars = 0;
        int c;
        while ((c = reader.Read()) >= 0)
        {
            var ch = (char)c;
            // A quote never closed makes the rest of the file one field, and a file of commas one row.
            if (++rowChars > limits.MaxRowChars || field.Length > limits.MaxFieldChars)
            {
                throw new HistoryImportTooLargeException("That file has a row too long to be a viewing history.");
            }
            if (quoted)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"') { field.Append('"'); reader.Read(); }
                    else quoted = false;
                }
                else field.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (ch == '\r') { }
            else if (ch == '\n')
            {
                row.Add(field.ToString()); field.Clear();
                rowChars = 0;
                budget.CountRow();
                if (row.Count > 1 || row[0].Length > 0) yield return row;
                row = [];
            }
            else field.Append(ch);
        }
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            if (row.Count > 1 || row[0].Length > 0) yield return row;
        }
    }

    /// <summary>
    /// What one <see cref="Parse"/> has read so far, over every file of the export.
    /// </summary>
    private sealed class ReadBudget(HistoryImportLimits limits)
    {
        private long bytes;
        private int rows;

        public HistoryImportLimits Limits => limits;

        public void CountBytes(int read)
        {
            bytes += read;
            if (bytes > limits.MaxTotalBytes)
            {
                throw new HistoryImportTooLargeException($"That archive unpacks to more than {limits.MaxTotalBytes / (1024 * 1024):N0} MB.");
            }
        }

        public void CountRow()
        {
            if (++rows > limits.MaxRows)
            {
                throw new HistoryImportTooLargeException($"That export has more than {limits.MaxRows:N0} rows.");
            }
        }
    }

    /// <summary>
    /// A file of the export, counted as it is read: over <see cref="HistoryImportLimits.MaxEntryBytes"/> for this one
    /// (<see cref="HistoryImportLimits.MaxJsonEntryBytes"/> too when it is JSON), or the budget for all of them, the read
    /// fails. It doesn't own the stream it reads.
    /// </summary>
    private sealed class CountedStream(Stream inner, ReadBudget budget, bool json = false) : Stream
    {
        private long read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Counted(inner.Read(buffer));

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Counted(int count)
        {
            read += count;
            if (json && read > budget.Limits.MaxJsonEntryBytes)
            {
                throw new HistoryImportTooLargeException($"A JSON file in that export is over {budget.Limits.MaxJsonEntryBytes / (1024 * 1024):N0} MB.");
            }
            if (read > budget.Limits.MaxEntryBytes)
            {
                throw new HistoryImportTooLargeException($"A file in that export is over {budget.Limits.MaxEntryBytes / (1024 * 1024):N0} MB unpacked.");
            }
            budget.CountBytes(count);
            return count;
        }
    }

    [GeneratedRegex(@"\s*\(((?:19|20)\d{2})\)\s*$")]
    private static partial Regex TrailingYear();

    [GeneratedRegex(@"^tt\d{5,10}$")]
    private static partial Regex ImdbId();

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex NotWord();
}
