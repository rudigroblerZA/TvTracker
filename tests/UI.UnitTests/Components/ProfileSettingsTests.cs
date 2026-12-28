using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Services;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// Settings' profile: a member's name, picture, timezone, region and language as Identity holds them, saved back
/// as changed, and a picture uploaded or removed. What became of a change is said through the status the Settings
/// page gives its sections, which is what these read.
/// </summary>
public class ProfileSettingsTests : PageTests
{
    private const string ProfilePath = "identity/api/v1/profile";
    private const string AvatarPath = "identity/api/v1/me/avatar";
    private const string Failed = "Something went wrong on our side. Please try again.";
    private const string Unread = "Your profile couldn't be read just now. Try again";

    private static readonly Profile Ann = new("ann", "Ann", "ann@example.com", null, "Africa/Johannesburg", "ZA", "en");
    private static readonly Profile WithPicture = Ann with { Avatar = "avatars/ann.webp", AvatarUploaded = true };

    /// <summary>
    /// What the Settings page would say at its top.
    /// </summary>
    private readonly SettingsStatus status = new();

    /// <summary>
    /// The browser's script that crops and shrinks a chosen picture.
    /// </summary>
    private readonly BunitJSModuleInterop avatarScript;

    public ProfileSettingsTests() => avatarScript = JSInterop.SetupModule("./_content/TvTracker.UI/avatar.js");

    private IRenderedComponent<ProfileSettings> Show() => Render<ProfileSettings>(p => p.AddCascadingValue(status));

    /// <summary>
    /// The section for <paramref name="profile"/>, once it is in.
    /// </summary>
    private IRenderedComponent<ProfileSettings> Open(Profile? profile = null)
    {
        Service.Get(ProfilePath, profile ?? Ann);
        var cut = Show();
        cut.WaitForElement("form");
        return cut;
    }

    /// <summary>
    /// The box a label is for, found by how the label starts.
    /// </summary>
    private static IElement Field(IRenderedComponent<ProfileSettings> cut, string label) =>
        cut.FindAll("label").Single(l => Text(l).StartsWith(label, StringComparison.Ordinal)).QuerySelector("input")!;

    private static IElement Button(IRenderedComponent<ProfileSettings> cut, string says) =>
        cut.FindAll("button").Single(b => Text(b) == says);

    /// <summary>
    /// The label that stands as the button of the hidden file input.
    /// </summary>
    private static IElement PictureButton(IRenderedComponent<ProfileSettings> cut) => cut.Find(".avatar-actions label");

    /// <summary>
    /// A picture as the browser's script hands it over.
    /// </summary>
    private sealed class Picture(byte[] bytes) : IJSStreamReference
    {
        public long Length => bytes.Length;

        public ValueTask<Stream> OpenReadStreamAsync(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<Stream>(new MemoryStream(bytes));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void The_profile_is_shown_as_identity_holds_it()
    {
        var cut = Open(Ann with { AvatarUrl = "https://pictures.example/ann.png" });

        Assert.Equal("Ann", Field(cut, "Display name").GetAttribute("value"));
        Assert.Equal("https://pictures.example/ann.png", Field(cut, "Or a picture's address").GetAttribute("value"));
        Assert.Equal("Africa/Johannesburg", Field(cut, "Timezone").GetAttribute("value"));
        Assert.Equal("ZA", Field(cut, "Region").GetAttribute("value"));
        Assert.Equal("en", Field(cut, "Language").GetAttribute("value"));
        Assert.Null(status.Error);
    }

    [Fact]
    public void Saving_sends_the_profile_as_changed_says_it_is_saved_and_tells_the_rest_of_the_app()
    {
        Service.On(HttpMethod.Put, ProfilePath, _ => Service.Json(Ann with { DisplayName = "Ann B", Region = "GB" }));
        var cut = Open();

        Field(cut, "Display name").Change("Ann B");
        Field(cut, "Region").Change("GB");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Profile saved.", status.Saved));
        Assert.Equal(["""{"displayName":"Ann B","avatarUrl":null,"timeZone":"Africa/Johannesburg","region":"GB","language":"en"}"""], Service.Sent(HttpMethod.Put, ProfilePath));
        Assert.Null(status.Error);
        // The header's name and the times on other pages go by the session's profile.
        Assert.Equal("Ann B", Services.GetRequiredService<UserSession>().Profile?.DisplayName);
    }

    [Fact]
    public void A_picture_address_a_timezone_and_a_language_are_sent_as_typed()
    {
        Service.On(HttpMethod.Put, ProfilePath, _ => Service.Json(Ann));
        var cut = Open();

        Field(cut, "Or a picture's address").Change("https://pictures.example/ann.png");
        Field(cut, "Timezone").Change("Europe/London");
        Field(cut, "Language").Change("af");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Profile saved.", status.Saved));
        Assert.Equal(["""{"displayName":"Ann","avatarUrl":"https://pictures.example/ann.png","timeZone":"Europe/London","region":"ZA","language":"af"}"""], Service.Sent(HttpMethod.Put, ProfilePath));
    }

    [Fact]
    public void A_profile_the_service_finds_wrong_says_what_to_check_and_can_be_saved_once_put_right()
    {
        Service.Fails(HttpMethod.Put, ProfilePath, HttpStatusCode.BadRequest);
        var cut = Open();
        Field(cut, "Timezone").Change("Joburg");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Check the timezone (e.g. Africa/Johannesburg), the two-letter region, and that a picture's address starts with https:// and is a JPEG, PNG or WebP anyone can open.", status.Error));
        Assert.Null(status.Saved);
        Assert.Equal("Joburg", Field(cut, "Timezone").GetAttribute("value"));

        Service.On(HttpMethod.Put, ProfilePath, _ => Service.Json(Ann));
        Field(cut, "Timezone").Change("Africa/Johannesburg");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Profile saved.", status.Saved));
        Assert.Null(status.Error);
    }

    [Theory]
    [InlineData("""{"errors":{"avatarUrl":["That picture is too big."]}}""", "That picture is too big.")]
    // Something else wrong too: what to check in all of them.
    [InlineData("""{"errors":{"avatarUrl":["That picture is too big."],"timeZone":["Unknown."]}}""", null)]
    [InlineData("""{"errors":{"timeZone":["Unknown."]}}""", null)]
    public void A_picture_the_service_refuses_is_said_in_its_words(string problem, string? said)
    {
        Service.On(HttpMethod.Put, ProfilePath, _ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(problem) });
        var cut = Open();

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.NotNull(status.Error));
        if (said is null)
        {
            Assert.StartsWith("Check the timezone", status.Error);
        }
        else
        {
            Assert.Equal(said, status.Error);
        }
    }

    [Fact]
    public void A_save_the_service_fails_says_so_and_not_that_the_profile_was_wrong()
    {
        Service.Fails(HttpMethod.Put, ProfilePath);
        var cut = Open();

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(Failed, status.Error));
        Assert.Null(status.Saved);
    }

    [Fact]
    public void A_device_that_does_not_know_its_timezone_leaves_the_one_typed()
    {
        var cut = Open();

        Button(cut, "Use this device's").Click();

        Assert.Equal("Africa/Johannesburg", Field(cut, "Timezone").GetAttribute("value"));
        Assert.Empty(Service.Sent(HttpMethod.Put, ProfilePath));
    }

    [Fact]
    public void With_no_picture_uploaded_one_can_be_and_there_is_none_to_remove()
    {
        var cut = Open();

        Assert.Equal("Upload a picture", Text(PictureButton(cut)));
        Assert.DoesNotContain("Remove", Texts(cut, "button"));
        Assert.Equal("image/jpeg,image/png,image/webp", cut.Find("input[type=file]").GetAttribute("accept"));
    }

    [Fact]
    public void With_a_picture_uploaded_it_can_be_changed_or_removed()
    {
        var cut = Open(WithPicture);

        Assert.Equal("Change picture", Text(PictureButton(cut)));
        Assert.Contains("Remove", Texts(cut, "button"));
    }

    [Fact]
    public void A_picture_chosen_is_sent_as_the_browser_cropped_it_and_said_to_be_saved()
    {
        avatarScript.Setup<IJSStreamReference?>("squared", _ => true).SetResult(new Picture([1, 2, 3, 4]));
        Service.On(HttpMethod.Put, AvatarPath, _ => Service.Json(WithPicture));
        var cut = Open();

        cut.Find("input[type=file]").Change("ann.png");

        cut.WaitForAssertion(() => Assert.Equal("Picture saved.", status.Saved));
        Assert.Equal(["""{"image":"AQIDBA=="}"""], Service.Sent(HttpMethod.Put, AvatarPath));
        cut.WaitForAssertion(() => Assert.Equal("Change picture", Text(PictureButton(cut))));
        Assert.Contains("Remove", Texts(cut, "button"));
        // Cropped to the square the large avatar needs on a sharp screen.
        Assert.Equal(256, Assert.Single(avatarScript.Invocations["squared"]).Arguments[1]);
        Assert.Equal("avatars/ann.webp", Services.GetRequiredService<UserSession>().Profile?.Avatar);
    }

    [Fact]
    public void While_a_picture_is_on_its_way_the_button_says_so_and_can_not_be_used()
    {
        var squared = avatarScript.Setup<IJSStreamReference?>("squared", _ => true);
        var cut = Open(WithPicture);
        Assert.Equal("false", PictureButton(cut).GetAttribute("aria-disabled"));

        cut.Find("input[type=file]").Change("ann.png");

        cut.WaitForAssertion(() => Assert.Equal("Uploading…", Text(PictureButton(cut))));
        Assert.Equal("true", PictureButton(cut).GetAttribute("aria-disabled"));
        Assert.True(cut.Find("input[type=file]").HasAttribute("disabled"));
        Assert.True(Button(cut, "Remove").HasAttribute("disabled"));

        squared.SetResult(null);

        cut.WaitForAssertion(() => Assert.Equal("Change picture", Text(PictureButton(cut))));
        Assert.Equal("false", PictureButton(cut).GetAttribute("aria-disabled"));
        Assert.False(Button(cut, "Remove").HasAttribute("disabled"));
    }

    [Fact]
    public void Closing_the_file_chooser_without_choosing_sends_nothing_and_says_nothing()
    {
        avatarScript.Setup<IJSStreamReference?>("squared", _ => true).SetResult(null);
        var cut = Open();

        cut.Find("input[type=file]").Change("");

        cut.WaitForAssertion(() => Assert.Single(avatarScript.Invocations["squared"]));
        Assert.Empty(Service.Sent(HttpMethod.Put, AvatarPath));
        Assert.Null(status.Saved);
        Assert.Null(status.Error);
    }

    [Fact]
    public void A_file_the_browser_can_not_read_as_a_picture_says_so_and_sends_nothing()
    {
        avatarScript.Setup<IJSStreamReference?>("squared", _ => true).SetException(new JSException("The source image could not be decoded."));
        var cut = Open();

        cut.Find("input[type=file]").Change("notes.txt");

        cut.WaitForAssertion(() => Assert.Equal("That file isn't a picture this can read. Try a JPEG or PNG.", status.Error));
        Assert.Empty(Service.Sent(HttpMethod.Put, AvatarPath));
        Assert.Null(status.Saved);
        cut.WaitForAssertion(() => Assert.Equal("Upload a picture", Text(PictureButton(cut))));
    }

    [Fact]
    public void A_picture_the_service_refuses_says_to_try_another_kind_and_one_can_be_chosen_again()
    {
        avatarScript.Setup<IJSStreamReference?>("squared", _ => true).SetResult(new Picture([1, 2, 3, 4]));
        Service.Fails(HttpMethod.Put, AvatarPath, HttpStatusCode.BadRequest);
        var cut = Open();

        cut.Find("input[type=file]").Change("ann.gif");

        cut.WaitForAssertion(() => Assert.Equal("That picture couldn't be used. Try a JPEG or PNG.", status.Error));
        cut.WaitForAssertion(() => Assert.Equal("Upload a picture", Text(PictureButton(cut))));

        Service.On(HttpMethod.Put, AvatarPath, _ => Service.Json(WithPicture));
        cut.Find("input[type=file]").Change("ann.png");

        cut.WaitForAssertion(() => Assert.Equal("Picture saved.", status.Saved));
        Assert.Null(status.Error);
    }

    [Fact]
    public void A_picture_the_service_fails_to_keep_says_so()
    {
        avatarScript.Setup<IJSStreamReference?>("squared", _ => true).SetResult(new Picture([1, 2, 3, 4]));
        Service.Fails(HttpMethod.Put, AvatarPath);
        var cut = Open();

        cut.Find("input[type=file]").Change("ann.png");

        cut.WaitForAssertion(() => Assert.Equal(Failed, status.Error));
        Assert.Null(status.Saved);
    }

    [Fact]
    public void Removing_the_picture_says_so_and_offers_to_upload_one_again()
    {
        Service.On(HttpMethod.Delete, AvatarPath, _ => Service.Json(Ann));
        var cut = Open(WithPicture);

        Button(cut, "Remove").Click();

        cut.WaitForAssertion(() => Assert.Equal("Picture removed.", status.Saved));
        Assert.Contains($"DELETE {AvatarPath}", Service.Calls);
        cut.WaitForAssertion(() => Assert.Equal("Upload a picture", Text(PictureButton(cut))));
        Assert.DoesNotContain("Remove", Texts(cut, "button"));
        Assert.False(Services.GetRequiredService<UserSession>().Profile?.AvatarUploaded);
    }

    [Fact]
    public void Removing_a_picture_fetched_from_an_address_forgets_the_address_so_a_later_save_doesnt_fetch_it_again()
    {
        Service.On(HttpMethod.Delete, AvatarPath, _ => Service.Json(Ann));
        var cut = Open(WithPicture with { AvatarUrl = "https://pictures.example/ann.png" });

        Button(cut, "Remove").Click();

        cut.WaitForAssertion(() => Assert.Equal("Picture removed.", status.Saved));
        cut.WaitForAssertion(() => Assert.True(string.IsNullOrEmpty(Field(cut, "Or a picture's address").GetAttribute("value"))));
    }

    [Fact]
    public void A_picture_that_can_not_be_removed_says_so_and_stays()
    {
        Service.Fails(HttpMethod.Delete, AvatarPath);
        var cut = Open(WithPicture);

        Button(cut, "Remove").Click();

        cut.WaitForAssertion(() => Assert.Equal(Failed, status.Error));
        Assert.Null(status.Saved);
        Assert.Equal("Change picture", Text(PictureButton(cut)));
    }

    [Fact]
    public void A_profile_that_can_not_be_read_says_so_and_does_not_leave_it_loading()
    {
        Service.Fails(HttpMethod.Get, ProfilePath);

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal(Failed, status.Error));
        cut.WaitForAssertion(() => Assert.Equal(Unread, Text(cut.Find("p.muted"))));
        Assert.Empty(cut.FindAll("form"));
    }

    [Fact]
    public void A_profile_that_could_not_be_read_is_read_when_asked_for_again()
    {
        Service.Fails(HttpMethod.Get, ProfilePath);
        var cut = Show();
        cut.WaitForAssertion(() => Assert.Equal(Unread, Text(cut.Find("p.muted"))));
        Service.Get(ProfilePath, Ann);

        Button(cut, "Try again").Click();

        cut.WaitForElement("form");
        Assert.Equal("Ann", Field(cut, "Display name").GetAttribute("value"));
        Assert.Equal("ZA", Field(cut, "Region").GetAttribute("value"));
        // And the page no longer says it couldn't be.
        Assert.Null(status.Error);
    }

    [Fact]
    public void An_identity_with_no_profile_for_the_member_does_not_leave_it_loading()
    {
        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal(Unread, Text(cut.Find("p.muted"))));
    }

    [Fact]
    public void A_session_that_has_ended_says_to_sign_in_again_and_does_not_leave_it_loading()
    {
        Service.Fails(HttpMethod.Get, ProfilePath, HttpStatusCode.Unauthorized);

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal("Your session has ended. Please sign in again.", status.Error));
        cut.WaitForAssertion(() => Assert.Equal(Unread, Text(cut.Find("p.muted"))));
    }
}
