namespace TvTracker.UI.Services;

/// <summary>
/// The moods Tonight offers as chips. A chip sends a fuller description than its label: the mood is compared with
/// shows' text by meaning.
/// </summary>
public static class TonightMoods
{
    public static readonly IReadOnlyList<(string Label, string Text)> All =
    [
        ("Light & funny", "light-hearted funny comedy"),
        ("Cosy", "cosy comforting feel-good"),
        ("Gripping", "gripping suspenseful thriller"),
        ("Mind-bending", "mind-bending mystery science fiction"),
        ("Dark", "dark intense crime drama"),
        ("Heartfelt", "emotional heartfelt drama about relationships"),
        ("Action", "action-packed adventure")
    ];

    /// <summary>
    /// What a plan says its mood is: the chip's label, or the member's own words.
    /// </summary>
    public static string Label(string text) => All.FirstOrDefault(m => m.Text == text).Label ?? text;
}
