using Microsoft.Extensions.Http.Resilience;

namespace Identity.API.Services;

public static class KeycloakAdminClientRegistration
{
    /// <summary>
    /// The client with the timeouts and retries every client has, except that a POST is sent once. Creating an account
    /// again after its answer was lost gets "taken" (409), which would read as somebody else's account; whoever asked
    /// (<see cref="KeycloakRetry"/>) starts over from what Keycloak has instead.
    /// </summary>
    public static IHttpClientBuilder AddKeycloakAdminClient(this IServiceCollection services)
    {
        var http = services.AddHttpClient<KeycloakAdminClient>().WithoutResilience();
        http.AddStandardResilienceHandler(options => options.Retry.DisableFor(HttpMethod.Post));
        return http;
    }
}
