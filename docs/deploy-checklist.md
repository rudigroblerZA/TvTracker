# What to configure before deploying

30 November 2026. Drawn from `scripts/deploy.sh`, `src/TvTracker.AppHost/AppHost.cs`, the README's "Deploying" and
"Before production" sections, `Flags/flagd.json` and the VM deployment review of 27 November. The README has the
detail for each item; this is the list to work down.

Each item is marked:

- **Must**: the deploy fails or the site is unusable without it.
- **Before members**: it deploys, but don't invite anyone until this is done.
- **Before charging**: needed only once plans are sold.
- **Optional**: a feature stays off until it is set.

Settings in capitals live in the deployment directory's `.env` (`~/tvtracker/.env`). Change one, then run
`scripts/deploy.sh` again.

## 1. The machine

| | Item | What to do |
| --- | --- | --- |
| Must | Tools | Docker with the compose plugin, the .NET SDK from `global.json`, the Aspire CLI (`dotnet tool install -g Aspire.Cli`), `jq`, `openssl` |
| Must | Ports | 80 and 443 open to the internet, unless your own proxy is in front (`PROXY_PORT`) |
| Must | Size | 16 GB of memory while images are built on the machine itself (the review's advice: stay on D4as_v5). The stack idles at about 4.6 GB across 24 containers |
| Before members | Disk | The review found the disk 80% full. Free space or grow it before the first real import: images, the Postgres volume and 14 days of backups all sit on it |
| Before members | Swap | The VM has no swap. Containers now have memory ceilings (in the compose file since this deploy; README, Deploying), so one runaway service is restarted instead of taking the machine down, but add swap as well. The ceilings are untried under load: if a container is restarted for memory, raise its limit in `AppHost.cs` |
| Before members | Running hours | The VM is switched off overnight today. A public site has to run all day. If you keep a schedule, make sure it deallocates the VM (a shutdown from inside the OS is still billed) |
| Before members | Stale files | Delete the untracked `docker-compose.yaml`, `.env` and `Caddyfile` at the repository root on the VM (review finding 7), so nobody starts the wrong stack from them |

## 2. Address and certificate

| | Item | What to do |
| --- | --- | --- |
| Must | `PUBLIC_HOST` | The site's host name, such as `tv.example.com`. Its DNS record must point at the machine before the first run: the certificate is issued at start. The site answers at this name only |
| Optional | `API_HOST` | A second name for the mobile gateway. Not needed: the gateway is already at `https://PUBLIC_HOST/api` |
| Optional | `PROXY_PORT` | Only if your own reverse proxy holds the certificate on 80 and 443. The deployment's Caddy then listens on that local port in plain HTTP |

## 3. Who runs it (shown in the privacy policy and terms)

| | Item | What to do |
| --- | --- | --- |
| Must | `OPERATOR_NAME`, `CONTACT_EMAIL` | The deploy stops without them |
| Before charging | `OPERATOR_ADDRESS`, `COMPANY_NUMBER`, `GOVERNING_LAW` | Postal address, registration and whose law the terms are under. Wanted by law from anyone selling to the public |
| Before charging | A lawyer's reading | `docs/legal-review.md` leaves twelve points open, starting with where the operator is established |

## 4. Accounts and sign-in

| | Item | What to do |
| --- | --- | --- |
| Must | Admin password | Generated on the first run: `grep APP_ADMIN_PASSWORD ~/tvtracker/.env`. Sign in as `admin`. `demo` and `admin`/`admin` do not exist in a deployment |
| Before members | Admins and moderators | `Admin:Users` and `Moderation:Users` match usernames, and registration is open. Create those accounts before telling anyone the address, or someone else can register the name. The names are in `src/TvTracker.AppHost/appsettings.json` (`admin` is there already), not in `.env`: to add one, edit that file and deploy again |
| Before members | `SMTP_HOST`, `SMTP_FROM`, `SMTP_USER`, `SMTP_PASSWORD`, `SMTP_PORT`, `SMTP_ENCRYPTION` | A mail account for Keycloak. Without it nobody can reset a password. With it, a new account must confirm its address before it can be used |
| Optional | `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` | Sign in with Google. Register `https://PUBLIC_HOST/realms/tvtracker/broker/google/endpoint` as the redirect in Google's console (README, Sign in with Google) |

## 5. Backups

| | Item | What to do |
| --- | --- | --- |
| Before members | `OFFSITE_BUCKET`, `OFFSITE_ENDPOINT`, `OFFSITE_REGION`, `OFFSITE_ACCESS_KEY`, `OFFSITE_SECRET_KEY`, `OFFSITE_PASSPHRASE`, `OFFSITE_KEEP_DAYS` | Not set today, so backups never leave the VM: losing the machine loses everything. Any S3-compatible bucket works and costs under $1 a month. Azure Blob Storage is not S3-compatible; use Backblaze B2, Cloudflare R2, AWS S3 or similar |
| Before members | The passphrase, kept elsewhere | Put `OFFSITE_PASSPHRASE` in a password manager. The copy of `.env` is encrypted with it; without it the copies cannot be read |
| Before members | `BACKUP_HOUR_UTC` | The daily backup is at 03:00 UTC by default, when the VM is off, so it is mostly missed. Move it to an hour the machine is running, or run the machine all day |
| Before members | A restore, tried once | `scripts/deploy-restore.sh --offsite latest`. The off-site path has only been tried against a local S3 server, never a real provider or a whole deployment |
| Optional | `BACKUP_KEEP_DAYS` | 14 by default |

## 6. Catalog

| | Item | What to do |
| --- | --- | --- |
| Before members | First import | `scripts/deploy-import.sh top 500` (or more). The sync worker fills in slowly by itself otherwise. An import from inside the containers has not been tried yet |
| Before charging | Data terms | TVmaze (the default) is CC BY-SA with credit; check its terms for a paid app. See `docs/business-feasibility.md`, section 1 |
| Optional | Catalog source | `Catalog:Provider` (`tvmaze`, `tvdb`, `wikidata`), set in the AppHost's configuration at publish. `TVDB_*` keys are needed for `tvdb` |
| Optional | `JUSTWATCH_*` | Where-to-watch by country. Leave empty until there is a partner contract |
| Optional | `TMDB_*` | A Research source for moderators. Leave empty on a paid deployment unless TMDB has agreed in writing |
| Optional | `GIPHY_*` | GIFs in comments |

## 7. Feature flags

Flags come from `Flags/flagd.json` on each deploy; an admin's changes on the flags page are kept in
`~/tvtracker/flags/overrides.json`. 48 of 74 are on by default. Decide these before opening:

| | Flag | Why it needs a decision |
| --- | --- | --- |
| Must | `payments` (on) | Checkout fails until a payment provider is configured. Turn it off on the flags page until section 8 is done |
| Optional | `research` (on) | Its chat model (`ai/qwen3:0.6B-Q4_K_M`) was never pulled on the VM. Research.API now fetches it at the first draft (about 400 MB), so nothing needs doing; the machine must be able to reach Docker Hub |
| Before members | `affiliates` (on) | No programme is configured in a deployment, so links are plain. Harmless, but turn it off if you want no click counting yet |
| Before members | `weekly-digest` (on) | Sends nothing until email is configured (section 9) |
| Optional | `taste-match` (on) | On by default since 30 November; it is in My shows, Match. Turn it off to hold it back |
| Optional | `plans`, `family-plan` (on) | Turn off to run with everything free |

## 8. Payments (before charging)

Pick one provider. For an operator in South Africa that is Polar: Stripe is only available there through Paystack.

| | Item | What to do |
| --- | --- | --- |
| Before charging | `PAYMENT_PROVIDER` | `polar` or `stripe` (`stripe` when empty) |
| Before charging | Polar | `POLAR_ACCESS_TOKEN`, `POLAR_WEBHOOK_SECRET`, `POLAR_PORTAL_URL`, and the four product ids: `POLAR_PRODUCT_PLUS_MONTH`, `POLAR_PRODUCT_PLUS_YEAR`, `POLAR_PRODUCT_FAMILY_MONTH`, `POLAR_PRODUCT_FAMILY_YEAR`. Create the four products in Polar first. Webhook: `https://PUBLIC_HOST/api/financials/api/v1/payments/webhooks/polar`, for the events `order.paid`, `order.refunded`, `subscription.canceled`, `subscription.uncanceled`, `subscription.past_due` and `subscription.revoked` |
| Before charging | Stripe | `STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET`, `STRIPE_PORTAL_URL`. Webhook: `https://PUBLIC_HOST/api/financials/api/v1/payments/webhooks/stripe`. The Stripe path collects no tax |
| Before charging | Prices | Pro $2.99 a month or $29.99 a year, Family $4.99 or $49.99, by default. Per-region prices go in `Payments:Prices` |
| Before charging | A test purchase | Buy, cancel and resume a plan on the deployment, and check the plan arrives. Then refund it in Polar's sandbox and check the plan ends and the member is told: the refund webhook's fields are not published, so it has only been tried against a guessed payload |

## 9. Notifications

| | Item | What to do |
| --- | --- | --- |
| Optional | Email alerts and the weekly digest | `EMAIL_CONNECTION_STRING` (Azure Communication Services) and `EMAIL_SENDER_ADDRESS` in `.env`. Without them no email is sent and deliveries show as failed |
| Optional | Browser push | `WEBPUSH_PUBLIC_KEY`, `WEBPUSH_PRIVATE_KEY` in `.env`; make a pair with `npx web-push generate-vapid-keys`. Empty, browsers are not offered push |
| Optional | Phone push | An Azure Notification Hubs connection string plus a token provider in the mobile app. Not built: the app does not offer push yet |

The in-app inbox works with none of these.

## 10. Android app

| | Item | What to do |
| --- | --- | --- |
| Before members | `ApplicationId` | `com.tvtracker.mobile` in `MobileApp.csproj`. It can never change once on Play: set it to a name under a domain you own first |
| Before members | Signing key | Create `upload.keystore` once and keep it and its password safe; Play ties the app to it |
| Before members | Build for the host | `-p:TvTrackerPublicHost=PUBLIC_HOST`; a Release build fails without it. By hand, or the Android workflow on GitHub, which needs the secrets `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS` |
| Before members | Play Console | Privacy policy `https://PUBLIC_HOST/privacy`, account deletion `https://PUBLIC_HOST/settings`, the data safety form, a reviewer's test account, content rating, store listing. Declare user-generated content (comments, GIFs) |
| Before charging | Affiliate links | Amazon allows its links in an app only once the app is approved, and they must be reachable without paying |

## 11. After the first deploy, check

1. `scripts/deploy.sh` ends with "Deployed", and `https://PUBLIC_HOST` loads with a valid certificate.
2. `admin` signs in and the admin pages open.
3. A new account can register, and with SMTP set, gets its confirmation email.
4. Search returns shows after the import.
5. `docker compose -p tvtracker logs offsite` says "copied <backup> to <bucket>".
6. `docker compose -p tvtracker ps` shows every container up after a reboot of the VM.
7. The dashboard is reachable only through `ssh -L 18888:localhost:18888 <server>`.
8. Rate limits count each visitor: this is fixed and was tried locally with two visitors behind one address (README, Before production). On the real deployment, check once that `docker compose -p tvtracker logs caddy` shows visitors' own addresses.

## Things this deploy brings that the last one did not have

- An Analytics database migration, `EventTimes` (#331). It only adds columns and runs by itself at start.
- Catalog.API's cache now takes answers up to 32 MB (it was the default 1 MB, which the whole-catalog answers outgrow). This is my reading of review finding 6, the HybridCache payload limit; I could not open the review to confirm which service it named.
- Container memory ceilings, browser push and email settings in `.env`, and the Research model fetched on first use (sections 1, 7 and 9).
- The Aspire dashboard (logs, traces, metrics, through the SSH tunnel) now runs the released image for the Aspire version in use, `mcr.microsoft.com/aspire/dashboard:17.0.0`, where it ran a tag from the nightly registry. The deploy pulls it; its stored telemetry starts empty, as it does on any restart.
- App admins open the ops dashboard from Settings, Admin (#345).

## Not settings, but known limits

- One copy of each service: the design cannot scale out as it stands.
- An event published before its queue exists is dropped on a very first start; harmless on an empty system.
- iOS is not ready: `NSAllowsLocalNetworking` has to come out by hand, and there is no build.
