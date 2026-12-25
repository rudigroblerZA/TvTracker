using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using OpenFeature;
using OpenFeature.Model;
using TvTracker;
using TvTracker.Tests;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;
using TvTracker.UI.Services;

namespace UI.UnitTests.Pages;

/// <summary>
/// Your plan: the plan a member is on, what each plan has, and, while payments are on, the subscription they pay
/// for (cancel it, keep it, manage billing) or the prices to buy one at.
/// </summary>
public class PlanPageTests : PageTests
{
    private const string MyPlan = "identity/api/v1/me/plan", Prices = "financials/api/v1/plans/prices", Subscription = "financials/api/v1/me/subscription",
        Checkout = "financials/api/v1/me/checkout", Cancel = "financials/api/v1/me/subscription/cancel", Resume = "financials/api/v1/me/subscription/resume";

    private static readonly UserPlan Free = new("free", "Free", null, true, null);

    private static readonly UserPlan Pro = new("plus", "Pro", null, true, new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc), "plus", true);

    private static readonly PlanPrices Sold = new("USD", 4.99m, 49, 7.99m, 79, "stripe");

    private static readonly PlanSubscription Running =
        new("plus", "month", true, false, new DateTime(2027, 1, 5, 0, 0, 0, DateTimeKind.Utc), null, "stripe", null);

    private static IElement Button(IRenderedComponent<PlanPage> cut, string text) => cut.FindAll("button").Single(b => Text(b) == text);

    /// <summary>
    /// The sentence that says which plan the member is on.
    /// </summary>
    private static string YoureOn(IRenderedComponent<PlanPage> cut) => Text(cut.FindAll("p").Single(p => Text(p).StartsWith("You're on", StringComparison.Ordinal)));

    /// <summary>
    /// A plan's card by its name.
    /// </summary>
    private static IElement Card(IRenderedComponent<PlanPage> cut, string plan) => cut.FindAll(".plan-card").Single(c => Text(c.QuerySelector("h2")!) == plan);

    private static List<string> Has(IRenderedComponent<PlanPage> cut, string plan) => [.. Card(cut, plan).QuerySelectorAll("li").Select(Text)];

    /// <summary>
    /// What each card offers to buy, as "Plan: price, price"; a card with nothing to buy is left out.
    /// </summary>
    private static List<string> ToBuy(IRenderedComponent<PlanPage> cut) =>
        [.. cut.FindAll(".plan-card").Where(c => c.QuerySelectorAll("button").Length > 0)
            .Select(c => $"{Text(c.QuerySelector("h2")!)}: {string.Join(", ", c.QuerySelectorAll("button").Select(Text))}")];

    /// <summary>
    /// The panel about the subscription the member pays for; null when there is none on the page.
    /// </summary>
    private static IElement? Paying(IRenderedComponent<PlanPage> cut) => cut.FindAll("section.panel").SingleOrDefault(s => !s.ClassList.Contains("plan-card"));

    /// <summary>
    /// The page as a member on <paramref name="plan"/> finds it, with plans on as they are wherever this page is.
    /// </summary>
    private IRenderedComponent<PlanPage> Open(UserPlan plan)
    {
        SignIn();
        FlagsOn.Add(FeatureFlags.Plans);
        Service.Get(MyPlan, plan);
        var cut = Render<PlanPage>();
        cut.WaitForAssertion(() => Assert.Contains("You're on", cut.Markup));
        return cut;
    }

    /// <summary>
    /// The page with payments on, once what payments add to it is in: the subscription's panel, or the prices.
    /// </summary>
    private IRenderedComponent<PlanPage> OpenPaying(UserPlan plan, PlanPrices? prices, PlanSubscription? subscription = null)
    {
        FlagsOn.Add(FeatureFlags.Payments);
        if (prices is not null)
        {
            Service.Get(Prices, prices);
        }
        if (subscription is not null)
        {
            Service.Get(Subscription, subscription);
        }
        var cut = Open(plan);
        if (subscription is { Active: true })
        {
            cut.WaitForAssertion(() => Assert.NotNull(Paying(cut)));
        }
        else if (prices?.Provider is not null && Services.GetRequiredService<IPlatformServices>().SellsPlans)
        {
            cut.WaitForAssertion(() => Assert.NotEmpty(ToBuy(cut)));
        }
        return cut;
    }

    [Fact]
    public void Signed_out_it_asks_to_sign_in()
    {
        var cut = Render<PlanPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see this.", cut.Markup));
        Assert.Empty(cut.FindAll(".plan-card"));
        Assert.Equal("settings", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void A_free_member_sees_their_plan_marked_among_the_three_and_nothing_to_buy_while_payments_are_off()
    {
        var cut = Open(Free);

        Assert.Equal("You're on Free.", YoureOn(cut));
        Assert.Equal(["Free", "Pro", "Family"], Texts(cut, ".plan-card h2"));
        Assert.Equal("Your plan", Text(Card(cut, "Free").QuerySelector(".tag")!));
        Assert.Empty(Card(cut, "Pro").QuerySelectorAll(".tag"));
        Assert.Empty(cut.FindAll("button"));
        Assert.Null(Paying(cut));
        Assert.Contains("Plans can't be bought here yet. Until they can, an admin can move you to Pro or Family, or someone on Family can invite you.", Texts(cut, "p"));
        // With payments off, nothing is asked of them.
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("GET financials/", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_card_says_what_its_plan_has_and_which_plan_it_builds_on()
    {
        var cut = Open(Free);

        Assert.Equal(["As many lists as you like", "Share lists on your profile or by link", "Tracking, ratings, lists and the basic insights"], Has(cut, "Free"));
        Assert.Equal(["As many lists as you like", "Share lists on your profile or by link", "Everything in Free"], Has(cut, "Pro"));
        Assert.Equal(["As many lists as you like", "Share lists on your profile or by link", "Shared with up to 5 people you invite", "Everything in Pro"], Has(cut, "Family"));
    }

    [Fact]
    public void A_plan_that_changed_says_since_when_and_isnt_told_plans_cant_be_bought()
    {
        var cut = Open(Pro);

        Assert.Equal("You're on Pro since 3 Nov 2026.", YoureOn(cut));
        Assert.Equal("Your plan", Text(Card(cut, "Pro").QuerySelector(".tag")!));
        Assert.Empty(Card(cut, "Free").QuerySelectorAll(".tag"));
        Assert.DoesNotContain("Plans can't be bought here yet.", cut.Markup);
    }

    [Fact]
    public void Family_through_someone_elses_plan_is_said_to_be_through_a_family()
    {
        var cut = Open(Pro with { Plan = "family", Name = "Family", Purchased = "free" });

        Assert.Equal("You're on Family since 3 Nov 2026, through a family you're in.", YoureOn(cut));
        Assert.Equal("Your plan", Text(Card(cut, "Family").QuerySelector(".tag")!));
    }

    [Fact]
    public void A_family_plan_of_ones_own_isnt_said_to_be_through_a_family()
    {
        var cut = Open(Pro with { Plan = "family", Name = "Family", Purchased = "family", ChangedAtUtc = null });

        Assert.Equal("You're on Family.", YoureOn(cut));
    }

    [Fact]
    public async Task Each_card_lists_the_insights_its_plan_adds_to_the_one_it_builds_on()
    {
        // As flagd.json marks them: paid insights for Pro and Family, by name; one without a name goes by its key, and
        // one that is switched off is part of no plan.
        Services.AddSingleton(await new PlanFlags(FlagsOn)
        {
            Insights =
            {
                [FeatureFlags.TvLife] = ("TV life", "plus,family", true),
                [FeatureFlags.EssentialCut] = ("Essential cut", "plus, family", true),
                [FeatureFlags.WhoSaidIt] = (null, "plus,family", true),
                [FeatureFlags.Birthdays] = ("Birthdays", "plus,family", false),
                [FeatureFlags.KnownFaces] = ("Known faces", "free,plus,family", true),
                [FeatureFlags.SixDegrees] = ("Six degrees", "family", true)
            }
        }.ClientAsync());

        var cut = Open(Free);

        Assert.Equal("And 1 insight: Known faces", Has(cut, "Free")[^1]);
        Assert.Equal("And 3 insights: Essential cut, TV life, who-said-it", Has(cut, "Pro")[^1]);
        // Family builds on Pro: only what Pro doesn't have.
        Assert.Equal("And 1 insight: Six degrees", Has(cut, "Family")[^1]);
    }

    [Fact]
    public void With_the_family_plan_on_a_free_member_is_pointed_at_joining_a_family()
    {
        FlagsOn.Add(FeatureFlags.FamilyPlan);
        var cut = Open(Free);

        cut.WaitForAssertion(() => Assert.Contains("Your family · join a family, or see who's in yours", Texts(cut, "p")));
        Assert.Equal("settings/family", cut.FindAll("a").Single(a => Text(a) == "Your family").GetAttribute("href"));
    }

    [Fact]
    public void With_the_family_plan_on_its_buyer_is_pointed_at_inviting_people()
    {
        FlagsOn.Add(FeatureFlags.FamilyPlan);
        var cut = Open(Pro with { Plan = "family", Name = "Family", Purchased = "family" });

        cut.WaitForAssertion(() => Assert.Contains("Your family · invite people to share your plan", Texts(cut, "p")));
    }

    [Fact]
    public void With_the_family_plan_off_there_is_no_link_to_a_family()
    {
        var cut = Open(Free);

        Assert.DoesNotContain(cut.FindAll("a"), a => Text(a) == "Your family");
    }

    [Fact]
    public void With_payments_on_and_a_provider_each_paid_plan_can_be_bought_by_the_month_or_the_year()
    {
        var cut = OpenPaying(Free, Sold);

        Assert.Equal(["Pro: $4.99 a month, $49.00 a year", "Family: $7.99 a month, $79.00 a year"], ToBuy(cut));
        Assert.DoesNotContain("Plans can't be bought here yet.", cut.Markup);
        Assert.Null(Paying(cut));
    }

    [Fact]
    public void Prices_in_another_currency_are_given_with_its_code()
    {
        var cut = OpenPaying(Free, Sold with { Currency = "ZAR", PlusMonth = 89, PlusYear = 890.5m });

        Assert.Equal("Pro: ZAR 89.00 a month, ZAR 890.50 a year", ToBuy(cut)[0]);
    }

    [Fact]
    public void With_payments_on_and_no_provider_nothing_can_be_bought_and_a_free_member_is_told_so()
    {
        var cut = OpenPaying(Free, Sold with { Provider = null });

        cut.WaitForAssertion(() => Assert.Contains($"GET {Subscription}", Service.Calls));
        Assert.Empty(ToBuy(cut));
        Assert.Contains("Plans can't be bought here yet.", cut.Markup);
    }

    [Fact]
    public void A_member_on_a_plan_an_admin_set_can_buy_the_other_paid_plan_but_not_their_own()
    {
        var cut = OpenPaying(Pro, Sold);

        Assert.Equal(["Family: $7.99 a month, $79.00 a year"], ToBuy(cut));
        Assert.Equal("Your plan", Text(Card(cut, "Pro").QuerySelector(".tag")!));
    }

    [Fact]
    public void Buying_a_plan_starts_a_checkout_for_it_and_goes_to_the_providers_page()
    {
        var cut = OpenPaying(Free, Sold);
        Service.On(HttpMethod.Post, Checkout, _ => Service.Json(new CheckoutLink("https://checkout.test/c/123")));

        Card(cut, "Family").QuerySelectorAll("button").Single(b => Text(b) == "$79.00 a year").Click();

        var went = Services.GetRequiredService<BunitNavigationManager>();
        cut.WaitForAssertion(() => Assert.NotEmpty(went.History));
        Assert.Equal("https://checkout.test/c/123", went.History.First().Uri);
        // Another site: the browser loads it, the app doesn't route to it.
        Assert.True(went.History.First().Options.ForceLoad);
        using var sent = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Checkout)));
        Assert.Equal(("family", "year"), (sent.RootElement.GetProperty("plan").GetString(), sent.RootElement.GetProperty("interval").GetString()));
    }

    [Fact]
    public void Buying_by_the_month_asks_for_the_month()
    {
        var cut = OpenPaying(Free, Sold);
        Service.On(HttpMethod.Post, Checkout, _ => Service.Json(new CheckoutLink("https://checkout.test/c/123")));

        Button(cut, "$4.99 a month").Click();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Post, Checkout)));
        using var sent = JsonDocument.Parse(Service.Sent(HttpMethod.Post, Checkout)[0]);
        Assert.Equal(("plus", "month"), (sent.RootElement.GetProperty("plan").GetString(), sent.RootElement.GetProperty("interval").GetString()));
    }

    [Fact]
    public void A_checkout_the_service_cant_start_gives_its_reason_and_the_plans_can_be_tried_again()
    {
        var cut = OpenPaying(Free, Sold);
        Service.On(HttpMethod.Post, Checkout, _ => StandInHttp.Json("""{"detail":"Plans can't be bought here yet.","status":503}""", HttpStatusCode.ServiceUnavailable));

        Button(cut, "$4.99 a month").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Plans can't be bought here yet."], Alerts(cut)));
        Assert.Empty(Services.GetRequiredService<BunitNavigationManager>().History);
        Assert.All(cut.FindAll(".plan-card button"), b => Assert.False(b.HasAttribute("disabled")));

        Service.On(HttpMethod.Post, Checkout, _ => Service.Json(new CheckoutLink("https://checkout.test/c/123")));
        Button(cut, "$4.99 a month").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(Services.GetRequiredService<BunitNavigationManager>().History));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void A_checkout_that_fails_says_so_and_trying_again_reads_the_page_again()
    {
        var cut = OpenPaying(Free, Sold);
        Service.Fails(HttpMethod.Post, Checkout, HttpStatusCode.BadGateway);

        Button(cut, "$49.00 a year").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        var reads = Service.Calls.Count(c => c == $"GET {Prices}");

        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.Empty(Alerts(cut)));
        Assert.Equal(reads + 1, Service.Calls.Count(c => c == $"GET {Prices}"));
        Assert.Single(Service.Sent(HttpMethod.Post, Checkout));
    }

    [Fact]
    public void A_checkout_refused_because_a_subscription_is_running_says_so()
    {
        var cut = OpenPaying(Free, Sold);
        // As Financials answers it: the sentence as JSON, not problem details.
        Service.On(HttpMethod.Post, Checkout, _ => StandInHttp.Json("\"You already have a subscription; cancel it before buying another plan.\"", HttpStatusCode.Conflict));

        Button(cut, "$4.99 a month").Click();

        cut.WaitForAssertion(() => Assert.Equal(["You already have a subscription; cancel it before buying another plan."], Alerts(cut)));
    }

    [Fact]
    public void A_running_subscription_says_when_it_renews_and_can_be_cancelled_and_nothing_else_can_be_bought()
    {
        var cut = OpenPaying(Pro, Sold, Running);

        Assert.StartsWith("Pro by the month, renews on 5 Jan 2027 .", Text(Paying(cut)!));
        Assert.Equal(["Cancel"], Paying(cut)!.QuerySelectorAll("button").Select(Text));
        Assert.DoesNotContain("The last payment didn't go through", Text(Paying(cut)!));
        Assert.Empty(Paying(cut)!.QuerySelectorAll("a"));
        // Switching is cancel, then buy.
        Assert.Empty(ToBuy(cut));
    }

    [Fact]
    public void A_family_subscription_by_the_year_is_named_so()
    {
        var cut = OpenPaying(Pro with { Plan = "family", Name = "Family", Purchased = "family" }, Sold, Running with { Plan = "family", Interval = "year" });

        Assert.StartsWith("Family by the year, renews on 5 Jan 2027 .", Text(Paying(cut)!));
    }

    [Fact]
    public void Cancelling_keeps_the_plan_until_the_period_ends_and_offers_to_keep_it_after_all()
    {
        var cut = OpenPaying(Pro, Sold, Running);
        Service.On(HttpMethod.Post, Cancel, _ => Service.Json(Running with { CancelAtPeriodEnd = true }));

        Button(cut, "Cancel").Click();

        cut.WaitForAssertion(() => Assert.StartsWith("Pro by the month, ends on 5 Jan 2027 .", Text(Paying(cut)!)));
        Assert.Single(Service.Calls, c => c == $"POST {Cancel}");
        Assert.Contains("You keep Pro until then, and go back to Free after; nothing you made goes.", Text(Paying(cut)!));
        Assert.Equal(["Keep Pro"], Paying(cut)!.QuerySelectorAll("button").Select(Text));
        Assert.False(Button(cut, "Keep Pro").HasAttribute("disabled"));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Keeping_a_subscription_set_to_end_makes_it_renew_again()
    {
        var cut = OpenPaying(Pro, Sold, Running with { CancelAtPeriodEnd = true });
        Service.On(HttpMethod.Post, Resume, _ => Service.Json(Running));

        Button(cut, "Keep Pro").Click();

        cut.WaitForAssertion(() => Assert.StartsWith("Pro by the month, renews on 5 Jan 2027 .", Text(Paying(cut)!)));
        Assert.Single(Service.Calls, c => c == $"POST {Resume}");
        Assert.Equal(["Cancel"], Paying(cut)!.QuerySelectorAll("button").Select(Text));
        Assert.DoesNotContain("You keep Pro until then", Text(Paying(cut)!));
    }

    [Fact]
    public void A_cancel_that_fails_says_so_and_leaves_the_subscription_as_it_was()
    {
        var cut = OpenPaying(Pro, Sold, Running);
        Service.On(HttpMethod.Post, Cancel,
            _ => StandInHttp.Json("""{"detail":"The payment provider didn't answer; nothing changed. Try again in a moment."}""", HttpStatusCode.ServiceUnavailable));

        Button(cut, "Cancel").Click();

        cut.WaitForAssertion(() => Assert.Equal(["The payment provider didn't answer; nothing changed. Try again in a moment."], Alerts(cut)));
        Assert.StartsWith("Pro by the month, renews on 5 Jan 2027 .", Text(Paying(cut)!));
        Assert.False(Button(cut, "Cancel").HasAttribute("disabled"));

        // And it goes through the next time.
        Service.On(HttpMethod.Post, Cancel, _ => Service.Json(Running with { CancelAtPeriodEnd = true }));
        Button(cut, "Cancel").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Keep Pro"], Paying(cut)!.QuerySelectorAll("button").Select(Text)));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Keeping_that_fails_says_so_and_the_subscription_is_still_set_to_end()
    {
        var cut = OpenPaying(Pro, Sold, Running with { CancelAtPeriodEnd = true });
        Service.Fails(HttpMethod.Post, Resume);

        Button(cut, "Keep Pro").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.StartsWith("Pro by the month, ends on 5 Jan 2027 .", Text(Paying(cut)!));
        Assert.False(Button(cut, "Keep Pro").HasAttribute("disabled"));
    }

    [Fact]
    public void A_payment_that_didnt_go_through_is_said_while_the_subscription_is_to_renew()
    {
        var cut = OpenPaying(Pro, Sold, Running with { PaymentFailedAtUtc = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc) });

        Assert.Contains("The last payment didn't go through. It will be tried again; check your card so you keep Pro.", Text(Paying(cut)!));
    }

    [Fact]
    public void A_payment_that_didnt_go_through_isnt_brought_up_once_the_subscription_is_set_to_end()
    {
        var cut = OpenPaying(Pro, Sold, Running with { CancelAtPeriodEnd = true, PaymentFailedAtUtc = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc) });

        Assert.DoesNotContain("The last payment didn't go through", Text(Paying(cut)!));
    }

    [Fact]
    public void A_providers_own_billing_page_opens_apart_from_the_app()
    {
        var cut = OpenPaying(Pro, Sold, Running with { ManageUrl = "https://billing.stripe.com/p/login/abc" });

        var link = Assert.Single(Paying(cut)!.QuerySelectorAll("a"));
        Assert.Equal(("Manage billing", "https://billing.stripe.com/p/login/abc", "_blank", "noopener"),
            (Text(link), link.GetAttribute("href"), link.GetAttribute("target"), link.GetAttribute("rel")));
        Assert.Contains("Manage billing: your card and invoices.", Text(Paying(cut)!));
    }

    [Fact]
    public void The_test_providers_page_is_in_the_app_and_is_called_what_it_is()
    {
        var cut = OpenPaying(Pro, Sold with { Provider = "test" }, Running with { Provider = "test", ManageUrl = "payments/test/subscription" });

        var link = Assert.Single(Paying(cut)!.QuerySelectorAll("a"));
        Assert.Equal(("The test provider's page", "payments/test/subscription", null), (Text(link), link.GetAttribute("href"), link.GetAttribute("target")));
        Assert.Contains("The test provider's page renews or ends it now.", Text(Paying(cut)!));
    }

    [Fact]
    public void A_subscription_that_has_ended_isnt_shown_and_a_plan_can_be_bought_again()
    {
        var cut = OpenPaying(Free, Sold, Running with { Active = false, EndedAtUtc = new DateTime(2026, 10, 5, 0, 0, 0, DateTimeKind.Utc) });

        Assert.Equal(["Pro: $4.99 a month, $49.00 a year", "Family: $7.99 a month, $79.00 a year"], ToBuy(cut));
        Assert.Null(Paying(cut));
    }

    [Fact]
    public void In_the_phone_app_the_plans_are_shown_with_nothing_to_buy_and_no_link_to_billing()
    {
        // The stores don't allow sending people to another checkout.
        Device.SellsPlans = false;
        var cut = OpenPaying(Pro, Sold, Running with { ManageUrl = "https://billing.stripe.com/p/login/abc" });

        Assert.StartsWith("Pro by the month, renews on 5 Jan 2027 .", Text(Paying(cut)!));
        Assert.Equal(["Cancel"], Paying(cut)!.QuerySelectorAll("button").Select(Text));
        Assert.Empty(Paying(cut)!.QuerySelectorAll("a"));
        Assert.Empty(ToBuy(cut));
    }

    [Fact]
    public void In_the_phone_app_a_free_member_is_offered_nothing_to_buy()
    {
        Device.SellsPlans = false;
        var cut = OpenPaying(Free, Sold);

        cut.WaitForAssertion(() => Assert.Contains($"GET {Prices}", Service.Calls));
        Assert.Empty(cut.FindAll("button"));
        Assert.Equal(["Free", "Pro", "Family"], Texts(cut, ".plan-card h2"));
    }

    // --- In the phone app, through its store ---------------------------------------------------------------------------

    private const string Claim = "financials/api/v1/me/store-purchases";

    private static readonly PlanPrices SoldInPlay = Sold with { Provider = null, Stores = ["googleplay"], StoreAccount = "the-members-tag" };

    private static readonly PlanSubscription FromPlay = Running with { Provider = "googleplay", AtStore = true, ManageUrl = "https://play.google.com/store/account/subscriptions?package=com.tvtracker.mobile" };

    /// <summary>
    /// The Android app, where Financials takes Play's purchases and Play sells the four plans at its own prices.
    /// </summary>
    private IRenderedComponent<PlanPage> OpenInPlay(UserPlan plan, PlanSubscription? subscription = null, PlanPrices? prices = null)
    {
        Device.SellsPlans = false;
        Store.Store = "googleplay";
        Store.Sells.AddRange([new("plus_month", "R 54,99"), new("plus_year", "R 549,99"), new("family_month", "R 89,99"), new("family_year", "R 899,99")]);
        var cut = OpenPaying(plan, prices ?? SoldInPlay, subscription);
        if (subscription is not { Active: true } && (prices ?? SoldInPlay).Stores is { Count: > 0 })
        {
            cut.WaitForAssertion(() => Assert.NotEmpty(ToBuy(cut)));
        }
        return cut;
    }

    [Fact]
    public void In_the_app_plans_are_sold_at_the_stores_own_prices()
    {
        var cut = OpenInPlay(Free);

        Assert.Equal(["Pro: R 54,99 a month, R 549,99 a year", "Family: R 89,99 a month, R 899,99 a year"], ToBuy(cut));
        Assert.Contains("Paid through Google Play", cut.Markup);
        Assert.DoesNotContain("Plans can't be bought here yet", cut.Markup);
    }

    [Fact]
    public void Only_what_the_store_has_can_be_bought()
    {
        Store.Sells.Add(new("plus_month", "R 54,99"));
        Device.SellsPlans = false;
        Store.Store = "googleplay";
        var cut = OpenPaying(Free, SoldInPlay);

        cut.WaitForAssertion(() => Assert.Equal(["Pro: R 54,99 a month"], ToBuy(cut)));
    }

    [Fact]
    public void A_store_Financials_cant_check_sells_nothing_however_ready_the_app_is()
    {
        // Financials checks Google Play's purchases here, and this is the iPhone app.
        Device.SellsPlans = false;
        Store.Store = "appstore";
        Store.Sells.Add(new("plus_month", "$2.99"));
        var cut = OpenPaying(Free, SoldInPlay);

        cut.WaitForAssertion(() => Assert.Contains($"GET {Prices}", Service.Calls));
        Assert.Empty(cut.FindAll("button"));
        Assert.Empty(Store.Asked);
    }

    [Fact]
    public void Buying_in_the_app_goes_through_the_store_and_the_purchase_is_presented_to_be_checked()
    {
        var cut = OpenInPlay(Free);
        Service.On(HttpMethod.Post, Claim, _ => Service.Json(FromPlay with { Plan = "family", Interval = "year" }));
        Service.Get(MyPlan, Pro with { Plan = "family", Name = "Family" });

        Card(cut, "Family").QuerySelectorAll("button").Single(b => Text(b) == "R 899,99 a year").Click();

        cut.WaitForAssertion(() => Assert.NotNull(Paying(cut)));
        // Bought as this member, and no checkout of the web's.
        Assert.Equal([("family_year", "the-members-tag")], Store.Asked);
        using var sent = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Claim)));
        Assert.Equal(("googleplay", "token-for-family_year"), (sent.RootElement.GetProperty("store").GetString(), sent.RootElement.GetProperty("token").GetString()));
        Assert.Empty(Service.Sent(HttpMethod.Post, Checkout));
        Assert.StartsWith("Family by the year, renews on 5 Jan 2027 .", Text(Paying(cut)!));
        cut.WaitForAssertion(() => Assert.StartsWith("You're on Family", YoureOn(cut)));
        Assert.Empty(ToBuy(cut));
    }

    [Fact]
    public void Closing_the_stores_sheet_without_buying_changes_nothing()
    {
        var cut = OpenInPlay(Free);
        Store.Buys = _ => new BillingResult(Cancelled: true);

        Button(cut, "R 54,99 a month").Click();

        cut.WaitForAssertion(() => Assert.Single(Store.Asked));
        Assert.Empty(Service.Sent(HttpMethod.Post, Claim));
        Assert.Empty(cut.FindAll("[role=status]"));
        Assert.All(cut.FindAll(".plan-card button"), b => Assert.False(b.HasAttribute("disabled")));
    }

    [Fact]
    public void A_purchase_the_store_refuses_or_is_still_taking_payment_for_says_so()
    {
        var cut = OpenInPlay(Free);
        Store.Buys = _ => BillingResult.Failed("Google Play couldn't take the payment.");
        Button(cut, "R 54,99 a month").Click();
        cut.WaitForAssertion(() => Assert.Equal(["Google Play couldn't take the payment."], Texts(cut, "[role=status]")));

        Store.Buys = _ => new BillingResult(Pending: true);
        Button(cut, "R 54,99 a month").Click();
        cut.WaitForAssertion(() => Assert.StartsWith("Your payment is still going through.", Texts(cut, "[role=status]").Single()));
        Assert.Empty(Service.Sent(HttpMethod.Post, Claim));
    }

    [Fact]
    public void A_purchase_Financials_wont_take_gives_its_reason()
    {
        var cut = OpenInPlay(Free);
        Service.On(HttpMethod.Post, Claim, _ => StandInHttp.Json("""{"detail":"The store didn't answer; your purchase is safe, and is picked up when you open this page again.","status":502}""", HttpStatusCode.BadGateway));

        Button(cut, "R 54,99 a month").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(Alerts(cut)));
        Assert.Null(Paying(cut));
    }

    [Fact]
    public void Opening_the_page_presents_what_the_store_account_already_owns()
    {
        // Bought, and the report never got through; or a new phone.
        Store.Owns.Add(new("plus_month", "a-token-from-before"));
        Service.On(HttpMethod.Post, Claim, _ => Service.Json(FromPlay));
        Device.SellsPlans = false;
        Store.Store = "googleplay";

        var cut = OpenPaying(Free, SoldInPlay);

        cut.WaitForAssertion(() => Assert.NotNull(Paying(cut)));
        using var sent = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Claim)));
        Assert.Equal("a-token-from-before", sent.RootElement.GetProperty("token").GetString());
    }

    [Fact]
    public void A_purchase_owned_by_the_store_account_that_isnt_this_members_is_passed_over_quietly()
    {
        Store.Owns.Add(new("plus_month", "someone-elses"));
        Service.On(HttpMethod.Post, Claim, _ => StandInHttp.Json("\"That purchase belongs to another account.\"", HttpStatusCode.Conflict));

        var cut = OpenInPlay(Free);

        Assert.Empty(Alerts(cut));
        Assert.Equal(4, cut.FindAll(".plan-card button").Count);
    }

    [Fact]
    public void Restoring_with_nothing_bought_says_so()
    {
        var cut = OpenInPlay(Free);

        Button(cut, "Restore purchases").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Nothing to restore: no plan was bought with this account in Google Play."], Texts(cut, "[role=status]")));
    }

    [Fact]
    public void A_stores_subscription_is_cancelled_at_the_store_wherever_it_is_looked_at()
    {
        // On the web too: the member bought in the Android app and opens the site.
        var cut = OpenPaying(Pro, Sold, FromPlay);

        Assert.Empty(Paying(cut)!.QuerySelectorAll("button"));
        Assert.Contains("Bought in Google Play: cancel or change it there.", Text(Paying(cut)!));
        var link = Assert.Single(Paying(cut)!.QuerySelectorAll("a"));
        Assert.Equal(("Open Google Play", FromPlay.ManageUrl), (Text(link), link.GetAttribute("href")));
    }

    [Fact]
    public void A_store_that_cant_be_reached_leaves_the_plans_with_nothing_to_buy()
    {
        Store.Reachable = false;
        Device.SellsPlans = false;
        Store.Store = "googleplay";
        Store.Sells.Add(new("plus_month", "R 54,99"));
        var cut = OpenPaying(Free, SoldInPlay);

        cut.WaitForAssertion(() => Assert.Contains($"GET {Prices}", Service.Calls));
        Assert.Empty(ToBuy(cut));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void When_the_plan_cant_be_read_it_says_so_and_trying_again_reads_it()
    {
        SignIn();
        FlagsOn.Add(FeatureFlags.Plans);
        Service.Fails(HttpMethod.Get, MyPlan);
        var cut = Render<PlanPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", cut.Markup);
        Assert.Empty(cut.FindAll(".plan-card"));

        Service.Get(MyPlan, Pro);
        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.Equal("You're on Pro since 3 Nov 2026.", YoureOn(cut)));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Without_a_connection_it_says_to_check_it()
    {
        SignIn();
        Service.Unreachable = true;
        var cut = Render<PlanPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Can't connect right now. Check your connection, or try again in a moment."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact]
    public void When_the_prices_cant_be_read_it_says_so_and_trying_again_reads_them()
    {
        SignIn();
        FlagsOn.Add(FeatureFlags.Plans);
        FlagsOn.Add(FeatureFlags.Payments);
        Service.Get(MyPlan, Free);
        Service.Fails(HttpMethod.Get, Prices);
        var cut = Render<PlanPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", cut.Markup);

        Service.Get(Prices, Sold);
        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, ToBuy(cut).Count));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void When_the_subscription_cant_be_read_it_says_so_and_trying_again_reads_it()
    {
        SignIn();
        FlagsOn.Add(FeatureFlags.Plans);
        FlagsOn.Add(FeatureFlags.Payments);
        Service.Get(MyPlan, Pro);
        Service.Get(Prices, Sold);
        Service.Fails(HttpMethod.Get, Subscription);
        var cut = Render<PlanPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));

        Service.Get(Subscription, Running);
        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.NotNull(Paying(cut)));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void A_plan_the_service_has_no_answer_for_doesnt_leave_the_page_loading()
    {
        SignIn();
        FlagsOn.Add(FeatureFlags.Plans);
        var cut = Render<PlanPage>();

        cut.WaitForAssertion(() => Assert.Contains($"GET {MyPlan}", Service.Calls));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
    }

    /// <summary>
    /// A flag server that also says, as flagd does from flagd.json's metadata, which plans an insight is part of and
    /// what it is called: <see cref="Insights"/> by flag, each with its name, its plans and whether it is turned on.
    /// Every other flag is on when it is in the test's own list.
    /// </summary>
    private sealed class PlanFlags(HashSet<string> on) : FeatureProvider
    {
        public Dictionary<string, (string? Name, string Plans, bool On)> Insights { get; } = [];

        public async Task<IFeatureClient> ClientAsync()
        {
            var domain = Guid.NewGuid().ToString("N");
            await Api.Instance.SetProviderAsync(domain, this);
            return Api.Instance.GetClient(domain);
        }

        public override Metadata GetMetadata() => new("stand-in with plans");

        public override Task<ResolutionDetails<bool>> ResolveBooleanValueAsync(string flagKey, bool defaultValue, EvaluationContext? context = null,
            CancellationToken cancellationToken = default)
        {
            if (!Insights.TryGetValue(flagKey, out var insight))
            {
                return Task.FromResult(new ResolutionDetails<bool>(flagKey, on.Contains(flagKey)));
            }
            var said = new Dictionary<string, object> { [FeatureFlags.PlansMetadata] = insight.Plans };
            if (insight.Name is not null)
            {
                said[FeatureFlags.NameMetadata] = insight.Name;
            }
            return Task.FromResult(new ResolutionDetails<bool>(flagKey, insight.On, flagMetadata: new ImmutableMetadata(said)));
        }

        public override Task<ResolutionDetails<string>> ResolveStringValueAsync(string flagKey, string defaultValue, EvaluationContext? context = null,
            CancellationToken cancellationToken = default) => Task.FromResult(new ResolutionDetails<string>(flagKey, defaultValue));

        public override Task<ResolutionDetails<int>> ResolveIntegerValueAsync(string flagKey, int defaultValue, EvaluationContext? context = null,
            CancellationToken cancellationToken = default) => Task.FromResult(new ResolutionDetails<int>(flagKey, defaultValue));

        public override Task<ResolutionDetails<double>> ResolveDoubleValueAsync(string flagKey, double defaultValue, EvaluationContext? context = null,
            CancellationToken cancellationToken = default) => Task.FromResult(new ResolutionDetails<double>(flagKey, defaultValue));

        public override Task<ResolutionDetails<Value>> ResolveStructureValueAsync(string flagKey, Value defaultValue, EvaluationContext? context = null,
            CancellationToken cancellationToken = default) => Task.FromResult(new ResolutionDetails<Value>(flagKey, defaultValue));
    }
}
