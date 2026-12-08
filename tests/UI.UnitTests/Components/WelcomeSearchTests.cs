using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.Tests;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The landing page's search by meaning, beyond what <see cref="WelcomeTests"/> reads of it on the page: the
/// examples to try, what shows while the catalog is asked, and that the latest question is the one answered.
/// </summary>
public class WelcomeSearchTests : PageTests
{
    private const string Shows = "catalog/api/v1/shows";

    private static PagedResult<ShowSummary> Found(params string[] titles) =>
        new([.. titles.Select(t => new ShowSummary(Guid.NewGuid(), t, null, 2013, ShowStatus.Ended, null, []))], 1, 24, titles.Length);

    private static string[] Hits(IRenderedComponent<WelcomeSearch> cut) => [.. cut.FindAll("a.lp-search-hit > span").Select(s => s.TextContent)];

    private static string?[] Pressed(IRenderedComponent<WelcomeSearch> cut) =>
        [.. cut.FindAll("button.lp-example").Where(b => b.GetAttribute("aria-pressed") == "true").Select(b => b.TextContent)];

    /// <summary>
    /// The section once its opening example has been answered.
    /// </summary>
    private IRenderedComponent<WelcomeSearch> Open()
    {
        var cut = Render<WelcomeSearch>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Searching…", cut.Markup));
        return cut;
    }

    [Fact]
    public void The_examples_are_offered_with_the_one_searched_marked_and_all_of_its_shows_a_link_away()
    {
        Service.Get(Shows, Found("Brooklyn Nine-Nine", "The Rookie"));

        var cut = Open();

        Assert.Equal(["buddy cop", "rich family fighting over the company", "stranded on an island", "found family in space"], Texts(cut, "button.lp-example"));
        Assert.Equal(["buddy cop"], Pressed(cut));
        Assert.Equal("Shows for “buddy cop” · See all", Text(cut.Find(".lp-search-results > p")));
        Assert.Equal("search?q=buddy%20cop", cut.Find(".lp-search-results > p a").GetAttribute("href"));
    }

    [Fact]
    public void Choosing_an_example_searches_for_it_and_marks_it()
    {
        Service.Get(Shows, Found("Brooklyn Nine-Nine"));
        var cut = Open();
        Service.Get(Shows, Found("Lost", "The Wilds"));

        cut.FindAll("button.lp-example")[2].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Lost", "The Wilds"], Hits(cut)));
        Assert.Contains("search=stranded%20on%20an%20island", Service.Queries(Shows)[^1]);
        Assert.Equal(["stranded on an island"], Pressed(cut));
        Assert.Equal("search?q=stranded%20on%20an%20island", cut.Find(".lp-search-results > p a").GetAttribute("href"));
    }

    [Fact]
    public void A_search_of_the_visitors_own_marks_no_example_and_is_trimmed()
    {
        Service.Get(Shows, Found("Brooklyn Nine-Nine"));
        var cut = Open();
        Service.Get(Shows, Found("BoJack Horseman"));

        cut.Find("input[type=search]").Input("  talking horse ");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(["BoJack Horseman"], Hits(cut)));
        Assert.Contains("search=talking%20horse", Service.Queries(Shows)[^1]);
        Assert.DoesNotContain("search=talking%20horse%20", Service.Queries(Shows)[^1]);
        Assert.Empty(Pressed(cut));
        Assert.Contains("Shows for “talking horse”", Text(cut.Find(".lp-search-results > p")));
    }

    [Fact]
    public void A_search_for_nothing_goes_back_to_the_first_example()
    {
        Service.Get(Shows, Found("Brooklyn Nine-Nine"));
        var cut = Open();
        cut.FindAll("button.lp-example")[1].Click();
        cut.WaitForAssertion(() => Assert.Equal(["rich family fighting over the company"], Pressed(cut)));

        cut.Find("input[type=search]").Input("   ");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(["buddy cop"], Pressed(cut)));
        Assert.Contains("search=buddy%20cop", Service.Queries(Shows)[^1]);
    }

    [Fact]
    public void No_more_than_six_shows_are_shown()
    {
        Service.Get(Shows, Found("One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight"));

        var cut = Open();

        Assert.Equal(["One", "Two", "Three", "Four", "Five", "Six"], Hits(cut));
    }

    [Fact]
    public void A_catalog_that_answers_with_nothing_is_read_as_no_shows_found()
    {
        var cut = Open();

        Assert.Equal("Nothing fits “buddy cop” yet. Try other words.", Text(cut.Find(".lp-search-results")));
    }

    [Fact]
    public void After_a_search_that_didnt_answer_the_next_one_shows_its_shows()
    {
        Service.Fails(HttpMethod.Get, Shows);
        var cut = Open();
        Assert.Contains("Search isn't answering right now.", cut.Find(".lp-search-results").TextContent);
        Service.Get(Shows, Found("Succession"));

        cut.FindAll("button.lp-example")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Succession"], Hits(cut)));
        Assert.DoesNotContain("Search isn't answering right now.", cut.Markup);
    }

    [Fact]
    public void While_the_catalog_is_asked_it_says_so_and_the_search_cant_be_sent_again()
    {
        Service.Get(Shows, Found("Brooklyn Nine-Nine"));
        var held = Hold("buddy%20cop");

        var cut = Render<WelcomeSearch>();

        cut.WaitForAssertion(() => Assert.Equal("Searching…", Text(cut.Find(".lp-search-results"))));
        Assert.Equal("true", cut.Find(".lp-search-results").GetAttribute("aria-busy"));
        Assert.True(cut.Find("button[type=submit]").HasAttribute("disabled"));

        held.SetResult();

        cut.WaitForAssertion(() => Assert.Equal(["Brooklyn Nine-Nine"], Hits(cut)));
        Assert.Equal("false", cut.Find(".lp-search-results").GetAttribute("aria-busy"));
        Assert.False(cut.Find("button[type=submit]").HasAttribute("disabled"));
    }

    [Fact]
    public async Task An_earlier_answer_arriving_late_doesnt_replace_the_latest_questions()
    {
        Service.Get($"{Shows}?page=1&pageSize=24&search=buddy%20cop", Found("Brooklyn Nine-Nine"));
        Service.Get($"{Shows}?page=1&pageSize=24&search=found%20family%20in%20space", Found("Firefly"));
        var held = Hold("buddy%20cop");
        var cut = Render<WelcomeSearch>();
        cut.WaitForAssertion(() => Assert.Single(Service.Queries(Shows)));

        cut.FindAll("button.lp-example")[3].Click();
        cut.WaitForAssertion(() => Assert.Equal(["Firefly"], Hits(cut)));
        held.SetResult();

        // The first question's answer comes, and is given the time to be shown if it were going to be.
        await Answered.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(["Firefly"], Hits(cut));
        Assert.Equal(["found family in space"], Pressed(cut));
        Assert.Equal("false", cut.Find(".lp-search-results").GetAttribute("aria-busy"));
    }

    private TaskCompletionSource Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Makes the searches whose query has <paramref name="search"/> wait until the returned source is set, so the
    /// section can be read while one is under way; <see cref="Answered"/> is set once one of them has been answered.
    /// </summary>
    private TaskCompletionSource Hold(string search)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Services.AddSingleton<IHttpClientFactory>(new Holding(Service.Http, search, release.Task, Answered));
        return release;
    }

    private sealed class Holding(StandInHttp services, string search, Task release, TaskCompletionSource answered) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            var to = services.CreateClient(name);
            return new HttpClient(new Waiting(to, search, release, answered)) { BaseAddress = to.BaseAddress };
        }

        private sealed class Waiting(HttpClient to, string search, Task release, TaskCompletionSource answered) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                // A request is sent once: the stand-in is handed a copy.
                using var copy = new HttpRequestMessage(request.Method, request.RequestUri);
                var response = await to.SendAsync(copy, cancellationToken);
                if (request.RequestUri!.Query.Contains(search, StringComparison.Ordinal))
                {
                    await release.WaitAsync(cancellationToken);
                    answered.TrySetResult();
                }
                return response;
            }
        }
    }
}
