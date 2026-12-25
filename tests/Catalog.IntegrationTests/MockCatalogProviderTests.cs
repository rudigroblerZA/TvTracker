using Catalog.SyncWorker.Providers;
using Microsoft.Extensions.Configuration;

namespace Catalog.IntegrationTests;

/// <summary>
/// The invented shows, which development without a network and the app store pictures (scripts/store-screenshots) use.
/// </summary>
public sealed class MockCatalogProviderTests
{
    private static readonly string Art = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../scripts/store-screenshots/posters.cjs"));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("http://localhost:8899/", "http://localhost:8899/mock-orbit-poster.jpg")]
    public async Task Shows_have_pictures_only_when_told_where_they_are(string? address, string? poster)
    {
        var show = await Provider(address).GetShowAsync("mock-orbit", TestContext.Current.CancellationToken);

        Assert.Equal(poster, show!.PosterUrl);
    }

    [Fact]
    public async Task Every_show_has_art_and_is_like_shows_that_exist()
    {
        var provider = Provider(null);
        var ids = await provider.GetFeaturedShowIdsAsync(TestContext.Current.CancellationToken);
        var art = await File.ReadAllTextAsync(Art, TestContext.Current.CancellationToken);

        Assert.Equal(ids.Count, ids.Distinct().Count());
        foreach (var id in ids)
        {
            Assert.Contains($"'{id}':", art);
            Assert.All((await provider.GetShowAsync(id, TestContext.Current.CancellationToken))!.SimilarExternalIds, similar => Assert.Contains(similar, ids));
        }
    }

    private static MockCatalogProvider Provider(string? pictures) =>
        new(TimeProvider.System, new ConfigurationBuilder().AddInMemoryCollection([new("Catalog:MockPictures", pictures)]).Build());
}
