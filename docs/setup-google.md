# Set up Google sign-in

Google sign-in is handled by Keycloak. Once configured, the sign-in and registration pages show a Google button, and a
first sign-in creates an account using the name and confirmed email address Google provides.

## Create an OAuth client

In the Google Cloud console, create an OAuth client ID of type **Web application**. Add the matching redirect URI:

| Environment | Authorized redirect URI |
| --- | --- |
| Deployment | `https://<PUBLIC_HOST>/realms/tvtracker/broker/google/endpoint` |
| Local development | `http://localhost:8080/realms/tvtracker/broker/google/endpoint` |

## Configure TvTracker

Give the app the client ID and secret:

- **Deployment:** set `GOOGLE_CLIENT_ID` and `GOOGLE_CLIENT_SECRET` in the deployment's `.env`, then run
  `scripts/deploy.sh` again.
- **Local development:** from `src/TvTracker.AppHost`, run:

  ```bash
  aspire secret set "Parameters:google-client-id" "<id>"
  aspire secret set "Parameters:google-client-secret" "<secret>"
  ```

Identity.API creates or updates Keycloak's Google identity provider when it starts (`RealmSecretsSeeder`). If neither
value is configured, it leaves the provider alone. Removing the values later does not remove a provider already in
Keycloak; remove that provider in Keycloak's admin console if needed.

An email already registered with a password is not silently taken over. Keycloak asks the person to prove they own the
existing account before linking Google sign-in.

The privacy policy describes what Google learns and what the app receives. Google Play billing is separate; see
[Set up payments](setup-payments.md#google-play-billing).
