using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.JSInterop;

namespace TvTracker.UI.Services;

/// <summary>
/// Keeps what a member was writing when their sign-in ended by itself, so it is there again once they have signed in.
/// A form says what it holds (<see cref="Keep{T}"/>) and asks for what was kept as it opens (<see cref="TakeAsync{T}"/>).
/// <list type="bullet">
/// <item><b>Nothing is stored while the session lasts:</b> the forms are read once, as it ends.</item>
/// <item><b>Only for whoever wrote it:</b> a draft carries their id, and is thrown away if somebody else signs in.</item>
/// <item><b>Where:</b> here, which is enough for the phone app, and with the host (<see cref="IPlatformServices.KeepDraftAsync"/>),
/// since signing in on the web loads the page afresh.</item>
/// </list>
/// </summary>
public sealed class Drafts : IDisposable
{
    private sealed record Draft(string UserId, JsonElement Form);

    /// <summary>
    /// Letters of every script as they are, not as six characters each: the browser's answer has to fit in one SignalR
    /// message. It is only ever read back as JSON, never put in a page as it is.
    /// </summary>
    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The longest draft given to the browser, which has to come back in one message: the web app allows for it (its Program.cs).
    /// </summary>
    public const int MaxBytes = 60 * 1024;

    private readonly ConnectionState connection;
    private readonly UserSession session;
    private readonly IPlatformServices platform;

    // The phone's background sync can be what finds the session ended, on a thread of its own: these are for whoever holds the lock.
    private readonly Lock gate = new();
    private readonly List<Form> forms = [];
    private readonly Dictionary<string, Draft> kept = [];
    private bool ended;

    public Drafts(ConnectionState connection, UserSession session, IPlatformServices platform)
    {
        (this.connection, this.session, this.platform) = (connection, session, platform);
        ended = connection.SessionEnded;
        connection.Changed += OnConnectionChanged;
    }

    public void Dispose() => connection.Changed -= OnConnectionChanged;

    /// <summary>
    /// Has the form read when the session ends, until the result is disposed.
    /// </summary>
    /// <param name="key">Which form, and about what ("comment:{episode}").</param>
    /// <param name="read">What is in it; null when there is nothing worth keeping.</param>
    public IDisposable Keep<T>(string key, Func<T?> read) where T : class
    {
        var form = new Form(this, key, () => read() is { } draft ? JsonSerializer.SerializeToElement(draft, Json) : null);
        lock (gate)
        {
            forms.Add(form);
        }
        return form;
    }

    /// <summary>
    /// What was in the form when the session ended, once; null when nothing was, or it was somebody else's. A visitor
    /// gets nothing and takes nothing: it waits for whoever signs in. Asks the browser, so from <c>OnAfterRenderAsync</c>.
    /// </summary>
    public async Task<T?> TakeAsync<T>(string key) where T : class
    {
        try
        {
            await session.EnsureLoadedAsync();
            if (session.UserId is not { } userId)
            {
                return null;
            }
            var stored = await platform.TakeDraftAsync(key);
            Draft? draft;
            lock (gate)
            {
                kept.Remove(key, out draft);
            }
            draft ??= stored is null ? null : JsonSerializer.Deserialize<Draft>(stored, Json);
            return draft?.UserId == userId ? draft.Form.Deserialize<T>(Json) : null;
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or OperationCanceledException or JsonException)
        {
            // A form without its draft is still a form.
            return null;
        }
    }

    private void OnConnectionChanged()
    {
        List<(string Key, Draft Draft)> toStore = [];
        lock (gate)
        {
            if (ended == connection.SessionEnded)
            {
                return;
            }
            ended = connection.SessionEnded;
            if (!ended)
            {
                // Signed in again with the page as it was (the phone app): a form still there has its words, and must not
                // be given them a second time later.
                foreach (var form in forms)
                {
                    kept.Remove(form.Key);
                }
                return;
            }
            // Read now: the page is about to become a visitor's, and the forms go with it.
            if (session.UserId is not { } userId)
            {
                return;
            }
            foreach (var form in forms)
            {
                if (ReadOrNull(form) is { } json)
                {
                    toStore.Add((form.Key, kept[form.Key] = new Draft(userId, json)));
                }
            }
        }
        foreach (var (key, draft) in toStore)
        {
            _ = StoreAsync(key, draft);
        }
    }

    /// <summary>
    /// Whatever goes wrong with a form, it is only its draft that is lost: the host is in the middle of signing the
    /// member out, and has to get to the end of it.
    /// </summary>
    private static JsonElement? ReadOrNull(Form form)
    {
        try
        {
            return form.Read();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task StoreAsync(string key, Draft draft)
    {
        try
        {
            var json = JsonSerializer.Serialize(draft, Json);
            // As the browser gives it back: a string in JSON. One too long for a message would end the page it comes back to.
            if (JsonSerializer.SerializeToUtf8Bytes(json, Json).Length <= MaxBytes)
            {
                await platform.KeepDraftAsync(key, json);
            }
        }
        catch (Exception)
        {
            // The browser has gone, or won't store it: signing in goes on without it.
        }
    }

    private sealed class Form(Drafts drafts, string key, Func<JsonElement?> read) : IDisposable
    {
        public string Key => key;

        public JsonElement? Read() => read();

        public void Dispose()
        {
            lock (drafts.gate)
            {
                drafts.forms.Remove(this);
            }
        }
    }
}

/// <summary>A comment being written on an episode, and the member's own comment being edited there.</summary>
public sealed record CommentDraft(string? Text, bool IsSpoiler, Models.GifPicture? Gif, Guid? Editing, string? EditText, bool EditIsSpoiler, bool Revealed);

public sealed record TipDraft(string Text, bool IsSpoiler);

public sealed record CorrectionDraft(string Field, string? Value, string? Note);

public sealed record ListDraft(string? Name, string? Description);

/// <summary>A league's questions being written; for a league not started yet, with the episode chosen for it.</summary>
public sealed record LeagueDraft(IReadOnlyList<Models.QuestionDraft> Questions, Guid? Episode = null);

/// <summary>What a moderator has made of the suggested corrections they haven't settled yet, by correction.</summary>
public sealed record ModerationDraft(IReadOnlyDictionary<Guid, string> Edits);
