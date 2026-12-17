# Suave shop

A small online shop you deploy to [Suave apps](https://suaveapps.com) in one click: products with pictures, options and stock, a cart, payment on Stripe's own page, and an admin to run it. Written in F# with [Suave](https://suave.io).

[![Deploy to Suave apps](https://suaveapps.com/assets/deploy-button.svg)](https://suaveapps.com/deploy?repo=SuaveIO/suave-shop)

## What it does

- **A storefront:** a product grid, a page per product with its pictures and options (sizes, colours), and a cart.
- **Payment on Stripe Checkout:** cards, Apple Pay and Google Pay, shipping addresses, promo codes and receipts are Stripe's. The shop never sees a card number.
- **Stock that cannot be oversold:** checking out reserves the items in the app's SQL database, in one transaction. Two buyers cannot both get the last one. A checkout left unpaid gives its items back when Stripe expires it, after 30 minutes.
- **Orders from Stripe's webhook:** a paid checkout becomes an order with the buyer's address. You mark it shipped. If you set up SMTP, each order is emailed to you.
- **Pictures in your own bucket:** any S3-compatible storage (Cloudflare R2, Backblaze B2, OVH, AWS S3). The admin uploads straight from your browser to the bucket.
- **An admin at `/admin`:** orders, products, options and stock, pictures, settings (name, currency, shipping countries and rates, colour), and a setup checklist.

## Set it up

1. **Deploy it** with the button above. You need a Suave apps account; the Hobby plan gives the database room to grow and lets you use your own domain. The shop says "Opening soon" until it is set up, and `/admin` shows what is missing.
2. **Choose an admin password.** In the app's **Secrets** tab on the dashboard, set `ADMIN_PASSWORD`.
3. **Connect Stripe**, starting with test mode:
   - Set `STRIPE_SECRET_KEY` to your test secret key (`sk_test_…`, from Stripe → Developers → API keys).
   - In Stripe → Developers → Webhooks, add an endpoint at `https://<your shop>/stripe/webhook` for the events `checkout.session.completed`, `checkout.session.async_payment_succeeded` and `checkout.session.expired`.
   - Set `STRIPE_WEBHOOK_SECRET` to that endpoint's signing secret (`whsec_…`).
4. **Add pictures (optional).** Make a bucket, make it publicly readable, and set:
   - `S3_ENDPOINT`, `S3_BUCKET`, `S3_ACCESS_KEY` and `S3_SECRET_KEY`;
   - `S3_REGION` (leave it unset for R2);
   - `IMAGES_URL`, the bucket's public address or a CDN in front of it.

   The Setup page in the admin shows the bucket's CORS rule to paste, so your browser can upload to it.
   Newer Stripe accounts have Managed Payments (Stripe as the seller of record) on by default. It takes no shipping address, so when the shop asks for one, its checkouts turn Managed Payments off for themselves. Your account's setting is left alone.
5. **Add products** in `/admin`, and buy one with Stripe's test card `4242 4242 4242 4242`. The order shows up in the admin.
6. **Go live:** swap in your live Stripe key and a live webhook's secret, and connect your domain in the app's **Domains** tab.

Optional: `SMTP_HOST`, `SMTP_USER`, `SMTP_PASSWORD` and `SMTP_FROM` (port 587) email you each order. Set the address that gets them in the admin's Settings.

## How it fits together

| File | What it is |
|---|---|
| `apps/shop/App.fs` | The app: the storefront and the admin. |
| `apps/shop/Store.fs` | The storefront, the cart, checkout and Stripe's webhook. |
| `apps/shop/Admin.fs` | The admin. |
| `apps/shop/Data.fs` | The schema (`Db.migrate`) and every query. |
| `apps/shop/templates/` | The pages, as [Liquid](https://shopify.github.io/liquid/) templates: `layout.liquid` around every page, the storefront's pages, and the admin's in `admin/`. |
| `apps/shop/assets/` | The stylesheet, and the admin's picture upload script. |
| `apps/shop/Views.fs` | What each page shows (its view model), rendered with [Suave.DotLiquid](https://www.nuget.org/packages/Suave.DotLiquid). |
| `apps/shop/Stripe.fs` | Stripe Checkout sessions and webhook signatures, over Stripe's HTTP API. |
| `apps/shop/S3.fs` | Presigned bucket URLs (AWS Signature Version 4). |
| `apps/shop/Cart.fs`, `Auth.fs`, `Config.fs` | The cart cookie, the admin's sign-in, the secrets and money. |

To change how the shop looks, edit the templates and `assets/shop.css`; the accent colour is a setting in the admin. View models hold ready-to-show values (prices formatted, dates written out), and every value a template prints is HTML-escaped, so a product name can never inject markup. Don't put values inside inline JavaScript, where escaping doesn't protect them: use a `data-` attribute, as `admin/product.liquid` does for the upload script.

The data lives in the app's SQL database (`Db` in `Suave.Hosting`, which Suave apps provides). Prices are kept in the currency's smallest unit, as Stripe takes them. The cart cookie only names options and quantities; names and prices always come from the database.

## Change it

Fork it, then link your copy on the dashboard's GitHub page: every push deploys. On Hobby, every pull request gets a preview with an empty database of its own, so you can try a change without touching your orders. `Suave.Hosting` (the database and secrets) comes from the platform, so the shop is built and run there rather than with a plain `dotnet build`. The parts that need no platform have tests: `dotnet run --project tests/Shop.Tests`.

Licensed under the [MIT license](LICENSE).
