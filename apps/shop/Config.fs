/// The shop's settings that live in the app's Secrets, and money.
module Shop.Config

open System
open System.Globalization

let private env (name : string) =
  match Environment.GetEnvironmentVariable name with
  | null -> None
  | v when String.IsNullOrWhiteSpace v -> None
  | v -> Some (v.Trim())

/// A secret the shop reads, and what it is for (shown on the setup checklist).
type Secret =
  { name : string
    purpose : string
    required : bool }

let secrets =
  [ { name = "ADMIN_PASSWORD"; purpose = "The password of /admin, where you add products and see orders."; required = true }
    { name = "STRIPE_SECRET_KEY"; purpose = "Your Stripe secret key (sk_test_… while you try it, sk_live_… to sell). Stripe → Developers → API keys."; required = true }
    { name = "STRIPE_WEBHOOK_SECRET"; purpose = "The signing secret (whsec_…) of the webhook below. Stripe → Developers → Webhooks."; required = true }
    { name = "S3_ENDPOINT"; purpose = "Your bucket's S3 endpoint, e.g. https://<account>.r2.cloudflarestorage.com or https://s3.us-west-004.backblazeb2.com."; required = false }
    { name = "S3_BUCKET"; purpose = "The bucket that holds product images."; required = false }
    { name = "S3_ACCESS_KEY"; purpose = "An access key that can write to the bucket."; required = false }
    { name = "S3_SECRET_KEY"; purpose = "That key's secret."; required = false }
    { name = "S3_REGION"; purpose = "The bucket's region; auto when not set (right for R2)."; required = false }
    { name = "IMAGES_URL"; purpose = "The public address of the bucket (or a CDN in front of it), where visitors load images."; required = false }
    { name = "SMTP_HOST"; purpose = "Optional: an SMTP server (port 587) to email you each order. With SMTP_USER, SMTP_PASSWORD and SMTP_FROM."; required = false } ]

let get (name : string) = env name

/// Required secrets that are not set: until there are none, the shop is closed.
let missingRequired () = secrets |> List.filter (fun s -> s.required && (env s.name).IsNone)

let isOpen () = (missingRequired ()).IsEmpty

type Bucket =
  { endpoint : Uri
    region : string
    bucket : string
    accessKey : string
    secretKey : string
    publicUrl : string }

/// The image bucket, when all its secrets are set.
let bucket () =
  match env "S3_ENDPOINT", env "S3_BUCKET", env "S3_ACCESS_KEY", env "S3_SECRET_KEY", env "IMAGES_URL" with
  | Some e, Some b, Some a, Some s, Some url ->
    match Uri.TryCreate(e, UriKind.Absolute) with
    | true, endpoint -> Some { endpoint = endpoint; region = defaultArg (env "S3_REGION") "auto"; bucket = b; accessKey = a; secretKey = s; publicUrl = url.TrimEnd '/' }
    | _ -> None
  | _ -> None

type Smtp =
  { host : string
    user : string
    password : string
    from : string }

let smtp () =
  match env "SMTP_HOST", env "SMTP_USER", env "SMTP_PASSWORD", env "SMTP_FROM" with
  | Some h, Some u, Some p, Some f -> Some { host = h; user = u; password = p; from = f }
  | _ -> None

let stripeKey () = defaultArg (env "STRIPE_SECRET_KEY") ""
let stripeWebhookSecret () = defaultArg (env "STRIPE_WEBHOOK_SECRET") ""
/// Stripe's API; tests point it at a stand-in.
let stripeApi () = defaultArg (env "STRIPE_API_BASE") "https://api.stripe.com"
let stripeTestMode () = (stripeKey ()).StartsWith "sk_test_" || (stripeKey ()).StartsWith "rk_test_"

// Money: amounts are kept in the currency's smallest unit, as Stripe takes them.

/// Currencies Stripe counts in whole units.
let private zeroDecimal =
  set [ "bif"; "clp"; "djf"; "gnf"; "jpy"; "kmf"; "krw"; "mga"; "pyg"; "rwf"; "ugx"; "vnd"; "vuv"; "xaf"; "xof"; "xpf" ]

let decimals (currency : string) = if zeroDecimal.Contains(currency.ToLowerInvariant()) then 0 else 2

/// "19.99" in usd is 1999; "1500" in jpy is 1500. None if it is not an amount.
let parseAmount (currency : string) (text : string) =
  match Decimal.TryParse(text.Trim().Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture) with
  | true, d when d >= 0m -> Some (int64 (Math.Round(d * pown 10m (decimals currency))))
  | _ -> None

/// 1999 in usd is "19.99".
let amountText (currency : string) (amount : int64) =
  let places = decimals currency
  if places = 0 then string amount
  else (decimal amount / pown 10m places).ToString("0." + String('0', places), CultureInfo.InvariantCulture)

let private symbols = dict [ "usd", "$"; "eur", "€"; "gbp", "£"; "jpy", "¥"; "aud", "A$"; "cad", "C$"; "nzd", "NZ$"; "chf", "CHF "; "brl", "R$"; "inr", "₹"; "mxn", "MX$" ]

/// 1999 in usd is "$19.99"; currencies without a symbol here show their code.
let money (currency : string) (amount : int64) =
  let c = currency.ToLowerInvariant()
  match symbols.TryGetValue c with
  | true, s -> s + amountText c amount
  | _ -> amountText c amount + " " + c.ToUpperInvariant()