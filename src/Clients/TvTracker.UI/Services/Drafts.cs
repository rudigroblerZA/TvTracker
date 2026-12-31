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
    private sealed record Draft(string UserId, string Json);

    private readonly ConnectionState connection;
    private readonly UserSession session;
    private readonly IPlatformServices platform;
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
        var form = new Form(this, key, () => read() is { } draft ? JsonSerializer.Serialize(draft) : null);
        forms.Add(form);
        return form;
    }

    /// <summary>
    /// What was in the form when the session ended, once; null when nothing was, or it was somebody else's. Asks the
    /// browser, so from <c>OnAfterRenderAsync</c>.
    /// </summary>
    public async Task<T?> TakeAsync<T>(string key) where T : class
    {
        try
        {
            var stored = await platform.TakeDraftAsync(key);
            if (!kept.Remove(key, out var draft) && stored is not null)
            {
                draft = JsonSerializer.Deserialize<Draft>(stored);
            }
            if (draft is null)
            {
                return null;
            }
            await session.EnsureLoadedAsync();
            return draft.UserId == session.UserId ? JsonSerializer.Deserialize<T>(draft.Json) : null;
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or OperationCanceledException or JsonException)
        {
            // A form without its draft is still a form.
            return null;
        }
    }

    private void OnConnectionChanged()
    {
        if (ended == connection.SessionEnded)
        {
            return;
        }
        ended = connection.SessionEnded;
        if (!ended)
        {
            // Signed in again with the page as it was (the phone app): a form still there has its words, and must not be
            // given them a second time later.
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
            if (form.Read() is { } json)
            {
                kept[form.Key] = new Draft(userId, json);
                _ = StoreAsync(form.Key, kept[form.Key]);
            }
        }
    }

    private async Task StoreAsync(string key, Draft draft)
    {
        try
        {
            await platform.KeepDraftAsync(key, JsonSerializer.Serialize(draft));
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or OperationCanceledException or InvalidOperationException)
        {
            // The browser has gone, or won't store it: signing in goes on without it.
        }
    }

    private sealed class Form(Drafts drafts, string key, Func<string?> read) : IDisposable
    {
        public string Key => key;

        public string? Read() => read();

        public void Dispose() => drafts.forms.Remove(this);
    }
}

/// <summary>A comment being written on an episode, and the member's own comment being edited there.</summary>
public sealed record CommentDraft(string? Text, bool IsSpoiler, Models.GifPicture? Gif, Guid? Editing, string? EditText, bool EditIsSpoiler, bool Revealed);

public sealed record TipDraft(string Text, bool IsSpoiler);

public sealed record CorrectionDraft(string Field, string? Value, string? Note);

public sealed record ListDraft(string? Name, string? Description);
