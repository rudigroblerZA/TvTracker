# Set up payments

Pro and Family subscriptions are sold on `/settings/plan`. Web checkout uses Stripe or Polar; the Android app uses
Google Play billing. In local development, the test provider is enabled by default and charges nothing.

## Local test payments

With no real provider configured, **Buy** opens the web app's `/dev/payments` page. **Pay** sends Financials a signed
test webhook; the linked subscription page can renew or end the subscription immediately. This is useful for testing
plan changes without payment credentials.

To try a real provider locally, use its test or sandbox credentials in the AppHost's user secrets. Provider webhooks
must reach the local Financials endpoint at `http://localhost:5115/api/v1/payments/webhooks/{provider}`. Stripe's CLI
forwards webhooks locally; Polar requires a public tunnel.

## Stripe

Start with Stripe test mode:

1. Create a webhook endpoint at
   `https://PUBLIC_HOST/api/financials/api/v1/payments/webhooks/stripe` for
   `invoice.paid`, `invoice.payment_failed`, `charge.refunded`, `charge.dispute.created`,
   `customer.subscription.updated` and `customer.subscription.deleted`.
2. Turn on the customer portal and copy its login link.
3. Configure the app:

   - **Deployment:** set `STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET` and `STRIPE_PORTAL_URL` in the deployment's
     `.env`. `STRIPE_WEBHOOK_SECRET` is the signing secret for the endpoint above.
   - **Local development:** from `src/TvTracker.AppHost`, store the test key:

     ```bash
     aspire secret set "Parameters:stripe-secret-key" "sk_test_..."
     ```

     Run the Stripe CLI and copy the signing secret (`whsec_…`) it prints:

     ```bash
     stripe listen --forward-to http://localhost:5115/api/v1/payments/webhooks/stripe
     ```

     In another terminal, store that signing secret:

     ```bash
     aspire secret set "Parameters:stripe-webhook-secret" "<whsec_...>"
     ```

     Optionally set `Parameters:stripe-portal-url` to the customer portal URL. With the Stripe key configured, Stripe
     replaces the local test provider. Test card
     `4242 4242 4242 4242` completes checkout.

Stripe checkout uses `Payments:Prices`; no Stripe products need to be created. The return URL is the web app's
`/settings/plan`.

## Polar

Polar is a merchant of record. Begin in its sandbox, which has separate tokens and products:

1. Create four recurring products: Pro monthly and yearly, and Family monthly and yearly. Set the billing interval and
   buyer-facing product name. Checkout uses the amount from `Payments:Prices`, not the product's Polar price.
2. Create an organization access token that can write checkouts and subscriptions.
3. Configure a webhook for `order.paid`, `order.refunded`, `subscription.canceled`, `subscription.uncanceled`,
   `subscription.past_due` and `subscription.revoked` at
   `https://PUBLIC_HOST/api/financials/api/v1/payments/webhooks/polar`. Save its signing secret.
4. Configure the app:

   - **Deployment:** set `PAYMENT_PROVIDER=polar`, `POLAR_ACCESS_TOKEN`, `POLAR_WEBHOOK_SECRET`,
     `POLAR_PRODUCT_PLUS_MONTH`, `POLAR_PRODUCT_PLUS_YEAR`, `POLAR_PRODUCT_FAMILY_MONTH` and
     `POLAR_PRODUCT_FAMILY_YEAR` in `.env`. Product variables hold the four product IDs. Optionally set
     `POLAR_PORTAL_URL` for the customer portal.
   - **Local development:** set `Parameters:polar-access-token`, `Parameters:polar-webhook-secret`,
     `Parameters:polar-product-plus-month`, `Parameters:polar-product-plus-year`,
     `Parameters:polar-product-family-month` and `Parameters:polar-product-family-year` as AppHost user secrets.
     With credentials set, the sandbox API is used by default (`https://sandbox-api.polar.sh/`); `Polar:ApiBase`
     can override it. Forward a public tunnel to the local webhook endpoint above.

   From `src/TvTracker.AppHost`, each value can be stored with
   `aspire secret set "Parameters:<name>" "<value>"`.

The Financials admin page can select Polar and reports missing configuration, but provider keys must be set outside
that page. Set the fee rate there to Polar's rate for the financial statement estimate.

## Google Play billing

Google Play billing is for subscriptions bought inside the Android app. The App Store and Microsoft Store are not
verified yet, so the iOS, Mac and Windows apps do not sell subscriptions.

1. In Play Console, create four subscriptions with IDs `plus_month`, `plus_year`, `family_month` and `family_year`.
   Give each one auto-renewing base plans (monthly or yearly) and set prices to match `Payments:Prices`.
2. Create a Google Cloud service account and JSON key. Invite the account in Play Console under **Users and
   permissions**, with **View financial data** and **Manage orders and subscriptions**. Financials uses the Android
   Publisher API to verify, cancel and acknowledge purchases.
3. Configure the app:

   - **Deployment:** set `GOOGLE_PLAY_PACKAGE` (normally `com.tvtracker.mobile`) and
     `GOOGLE_PLAY_SERVICE_ACCOUNT` in `.env`. The latter is the JSON key encoded as one base64 line, for example
     `base64 -w0 key.json`.
   - **Local development:** set AppHost user secrets `Parameters:google-play-package` and
     `Parameters:google-play-service-account`. The service account value can be the JSON itself or its base64 form.

     From `src/TvTracker.AppHost`, for example:

     ```bash
     aspire secret set "Parameters:google-play-package" "com.tvtracker.mobile"
     aspire secret set "Parameters:google-play-service-account" "<json-or-base64>"
     ```
4. Before the first sale, use **Check Google Play** under Payment provider on the admin Financials page, or call
   `GET /api/financials/api/v1/admin/payments/stores/googleplay/check`. The check reports whether the package and key
   are configured, whether all four products have an active base plan, each product's state (`ready`,
   `no-active-base-plan` or `missing`), and any error Google returns.

### Optional real-time notifications

Create a Pub/Sub topic and configure it in Play Console under Monetization setup. Add a push subscription to
`https://PUBLIC_HOST/api/financials/api/v1/payments/stores/googleplay/notifications?token=SECRET`, then set that
secret as `GOOGLE_PLAY_NOTIFICATION_TOKEN` in `.env`.

A notification only prompts the app to ask Google about a purchase; it cannot change a plan by itself. Without
notifications, renewals, cancellations and expirations are discovered by polling Play when a paid period ends
(every half hour) and whenever the member opens the plan page. Refunds are only received through a notification.

After setup, the plan page links to Google Play to cancel or resume a store subscription, and offers **Restore
purchases** for a new phone, reinstall or missed purchase report. Deleting the account or a full refund stops the
subscription at Play.

The Google Play verifier uses Google's Android Publisher API (v3) and is tested against a stand-in; no purchase has
yet been made on a device.
