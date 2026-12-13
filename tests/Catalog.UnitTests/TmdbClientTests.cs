using System.Net;
using System.Text;
using Catalog.SyncWorker.Tmdb;
using Microsoft.Extensions.Options;

namespace Catalog.UnitTests;

/// <summary>
/// The TMDB client against canned answers: what it asks for, how it reads an answer, and what a refusal becomes.
/// </summary>
public sealed class TmdbClientTests : IDisposable
{
    private readonly FakeTmdb tmdb = new();
    private readonly HttpClient http;
    private readonly TmdbClient client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TmdbClientTests()
    {
        http = new HttpClient(tmdb) { BaseAddress = new Uri("https://tmdb.test/3/") };
        client = new TmdbClient(http, Options.Create(new TmdbOptions { Token = "read-token" }));
    }

    public void Dispose()
    {
        http.Dispose();
        tmdb.Dispose();
    }

    /// <summary>
    /// TMDB, as far as these tests go: one answer for whatever is asked, and what was asked.
    /// </summary>
    private sealed class FakeTmdb : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string Body { get; set; } = "{}";

        public List<(string Path, string? Authorization)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString()));
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task A_show_is_asked_for_by_imdb_id_with_the_token_in_the_header()
    {
        tmdb.Body = """
            {
              "movie_results": [],
              "tv_results": [ { "id": 1396, "name": "Breaking Bad", "vote_average": 8.926, "vote_count": 15432 } ]
            }
            """;

        var show = await client.ShowByImdbAsync("tt0903747", Ct);

        Assert.Equal([("/3/find/tt0903747?external_source=imdb_id", "Bearer read-token")], tmdb.Requests);
        Assert.Equal(new TmdbShow(1396, 8.926, 15432), show);
    }

    [Theory]
    [InlineData("""{ "movie_results": [ { "id": 603, "vote_average": 8.2, "vote_count": 26000 } ], "tv_results": [] }""")]
    [InlineData("{}")]
    public async Task An_id_tmdb_has_no_show_under_is_nobody(string body)
    {
        tmdb.Body = body;

        Assert.Null(await client.ShowByImdbAsync("tt0133093", Ct));
    }

    [Fact]
    public async Task Not_found_is_nobody_and_a_refused_token_is_said_so()
    {
        tmdb.Status = HttpStatusCode.NotFound;
        Assert.Null(await client.ShowByImdbAsync("tt0000000", Ct));

        tmdb.Status = HttpStatusCode.Unauthorized;
        await Assert.ThrowsAsync<TmdbRefusedException>(() => client.ShowByImdbAsync("tt0903747", Ct));

        tmdb.Status = HttpStatusCode.InternalServerError;
        await Assert.ThrowsAsync<HttpRequestException>(() => client.ShowByImdbAsync("tt0903747", Ct));
    }
}
