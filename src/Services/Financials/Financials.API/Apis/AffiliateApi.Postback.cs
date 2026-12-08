using System.Globalization;
using Financials.API.Services;
using Financials.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Financials.API.Apis;

// A network reporting a sale: the postback, and telling whether the click it names is known or still on its way.
public static partial class AffiliateApi
{
    /// <summary>
    /// A network's server-to-server postback: <c>?click={click id}&amp;transaction={its id}&amp;amount={commission}&amp;key={secret}</c>.
    /// Unknown programs, wrong keys and clicks that didn't go through this program all get 404, so the address says
    /// nothing to someone guessing; a repeated transaction is answered as already counted.
    /// </summary>
    private static async Task<Results<Ok<string>, NotFound, ValidationProblem>> PostbackAsync(string program, string? click, string? transaction,
        string? amount, string? currency, string? key, FinancialsContext db, AffiliatePrograms programs, TimeProvider time,
        CancellationToken ct)
    {
        // Switched-off programs too: a sale for a click sent before the switch still counts.
        var found = (await programs.AllAsync(ct)).FirstOrDefault(p => string.Equals(p.Name, program, StringComparison.OrdinalIgnoreCase));
        if (found is null || !AffiliateNetworks.KeyMatches(found, key) || !Guid.TryParse(click, out var clickId))
        {
            return TypedResults.NotFound();
        }

        var problem = !decimal.TryParse(amount ?? "0", NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value < 0 || value > 100_000
                ? "amount is a commission of 0 to 100000, with a dot for decimals."
            : currency is { Length: > 0 } && !string.Equals(currency, found.Currency, StringComparison.OrdinalIgnoreCase)
                ? $"This program is paid in {found.Currency}."
            : transaction is { Length: > 128 } ? "transaction is at most 128 characters."
            : null;
        if (problem is not null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["postback"] = [problem] });
        }

        if (!await ClickKnownAsync(db, clickId, found.Name, time, ct))
        {
            return TypedResults.NotFound();
        }

        var transactionId = transaction is { Length: > 0 } ? transaction : clickId.ToString("N");
        if (await db.AffiliateConversions.AnyAsync(c => c.Program == found.Name && c.TransactionId == transactionId, ct))
        {
            return TypedResults.Ok("already counted");
        }

        db.AffiliateConversions.Add(new AffiliateConversion
        {
            Id = Guid.CreateVersion7(),
            ClickId = clickId,
            Program = found.Name,
            TransactionId = transactionId,
            Amount = Math.Round(value, 2),
            Currency = found.Currency.ToUpperInvariant(),
            ReceivedAtUtc = time.GetUtcNow().UtcDateTime
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The same postback twice at once: the unique index let the other one count it.
            db.ChangeTracker.Clear();
            if (await db.AffiliateConversions.AnyAsync(c => c.Program == found.Name && c.TransactionId == transactionId, ct))
            {
                return TypedResults.Ok("already counted");
            }
            throw;
        }
        return TypedResults.Ok("ok");
    }

    private const int ClickWaits = 6;
    private static readonly TimeSpan ClickWait = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// A click this recent may still be on its way here from Catalog.API.
    /// </summary>
    private static readonly TimeSpan ClickInFlight = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How far Catalog.API's clock may run ahead of this one.
    /// </summary>
    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The click a postback names, sent through this program. The click comes from Catalog.API as an event, so a sale
    /// reported within moments of the click (the test network's page) may be a beat ahead of it. Only then is it waited
    /// for, a few seconds: the click's id says when it was made (<see cref="MadeAt"/>), and an older or foreign id is
    /// answered at once.
    /// </summary>
    private static async Task<bool> ClickKnownAsync(FinancialsContext db, Guid clickId, string program, TimeProvider time, CancellationToken ct)
    {
        var waits = InFlight(clickId, time.GetUtcNow()) ? ClickWaits : 0;
        for (var attempt = 0; ; attempt++)
        {
            if (await db.OutboundClicks.AnyAsync(c => c.Id == clickId && c.Program == program, ct))
            {
                return true;
            }
            if (attempt >= waits)
            {
                return false;
            }
            await Task.Delay(ClickWait, time, ct);
        }
    }

    /// <summary>
    /// Whether a click may still be on its way here: made in the last moments, by its id's own account. One dated ahead
    /// of now (a made-up id) isn't, any more than an old one.
    /// </summary>
    internal static bool InFlight(Guid clickId, DateTimeOffset now) =>
        MadeAt(clickId) is { } made && now - made is var age && age > -ClockSkew && age < ClickInFlight;

    /// <summary>
    /// When a click id was made: Catalog.API makes them as version 7 ids, whose first 48 bits are the time in
    /// milliseconds. Null for any other kind of id, and for one whose time is past what a date can hold.
    /// </summary>
    internal static DateTimeOffset? MadeAt(Guid clickId)
    {
        if (clickId.Version != 7)
        {
            return null;
        }
        var bytes = clickId.ToByteArray(bigEndian: true);
        long milliseconds = 0;
        for (var i = 0; i < 6; i++)
        {
            milliseconds = milliseconds << 8 | bytes[i];
        }
        return milliseconds <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
    }
}
