namespace TvTracker.UI.Models;

/// <summary>
/// Whether an app store is set up to sell plans (Financials.API's <c>StoreCheckDto</c>).
/// </summary>
/// <param name="Configured">The settings the service needs to ask the store are there.</param>
/// <param name="Ready">Every product is in the store and can be bought.</param>
/// <param name="Problem">What is in the way, in a sentence; null when ready.</param>
public record StoreCheck(bool Configured, bool Ready, string? Problem, IReadOnlyList<StoreProductState> Products);

/// <summary>
/// One of the app's products in the store.
/// </summary>
/// <param name="State">"ready", "no-active-base-plan" or "missing".</param>
public record StoreProductState(string Id, string State);
