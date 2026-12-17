/// The little of Stripe the shop needs, over its HTTP API: a Checkout session
/// to pay on Stripe's own page, and webhook events, checked by signature.
module Shop.Stripe

open System
open System.Net.Http
open System.Net.Http.Headers
open System.Security.Cryptography
open System.Text
open System.Text.Json

// Webhooks

/// How old a signed event may be: older ones are refused, so a captured one cannot be replayed later.
let tolerance = TimeSpan.FromMinutes 5.

/// Checks the Stripe-Signature header (`t=<unix time>,v1=<hex hmac>,...`) of
/// `payload` against the endpoint's signing secret.
let verify (secret : string) (payload : string) (header : string) (now : DateTimeOffset) : Result<unit, string> =
  if String.IsNullOrEmpty secret then Error "the webhook's signing secret is not set"
  elif String.IsNullOrEmpty header then Error "no Stripe-Signature header"
  else
    let parts =
      header.Split(',', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
      |> Array.choose (fun p -> match p.IndexOf '=' with -1 -> None | i -> Some (p.Substring(0, i), p.Substring(i + 1)))
    let timestamp = parts |> Array.tryPick (fun (k, v) -> if k = "t" then (match Int64.TryParse v with true, t -> Some t | _ -> None) else None)
    let signatures = parts |> Array.choose (fun (k, v) -> if k = "v1" then Some v else None)
    match timestamp with
    | None -> Error "the signature has no timestamp"
    | Some t ->
      let expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes secret, Encoding.UTF8.GetBytes(sprintf "%d.%s" t payload))
      let matches (s : string) =
        try CryptographicOperations.FixedTimeEquals(ReadOnlySpan(Convert.FromHexString s), ReadOnlySpan expected)
        with _ -> false
      if not (signatures |> Array.exists matches) then Error "the signature does not match"
      elif abs ((now - DateTimeOffset.FromUnixTimeSeconds t).TotalSeconds) > tolerance.TotalSeconds then Error "the event is too old"
      else Ok ()

/// Signs `payload` as Stripe does, at `time`: for tests and local trials.
let sign (secret : string) (payload : string) (time : DateTimeOffset) =
  let t = time.ToUnixTimeSeconds()
  let mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes secret, Encoding.UTF8.GetBytes(sprintf "%d.%s" t payload))
  sprintf "t=%d,v1=%s" t (Convert.ToHexString(mac).ToLowerInvariant())

type Address =
  { name : string
    line1 : string
    line2 : string
    city : string
    state : string
    postalCode : string
    country : string }

/// What the shop reads from a Checkout session in an event.
type Session =
  { id : string
    orderId : int64 option
    email : string
    customerName : string
    shipping : Address option
    amountTotal : int64
    currency : string
    paymentIntent : string }

type Event =
  | Completed of Session
  | Expired of Session
  | Other of string

let private str (e : JsonElement) (name : string) =
  match e.ValueKind with
  | JsonValueKind.Object ->
    match e.TryGetProperty name with
    | true, v when v.ValueKind = JsonValueKind.String -> v.GetString()
    | _ -> ""
  | _ -> ""

let private child (e : JsonElement) (name : string) =
  match e.ValueKind with
  | JsonValueKind.Object ->
    match e.TryGetProperty name with
    | true, v when v.ValueKind = JsonValueKind.Object -> Some v
    | _ -> None
  | _ -> None

let private session (o : JsonElement) =
  // Newer API versions keep the address under collected_information.
  let shipping =
    (child o "collected_information" |> Option.bind (fun c -> child c "shipping_details"))
    |> Option.orElse (child o "shipping_details")
    |> Option.bind (fun s ->
      child s "address" |> Option.map (fun a ->
        { name = str s "name"; line1 = str a "line1"; line2 = str a "line2"; city = str a "city"; state = str a "state"
          postalCode = str a "postal_code"; country = str a "country" }))
  let customer = child o "customer_details"
  { id = str o "id"
    orderId = match Int64.TryParse(str o "client_reference_id") with | true, n -> Some n | _ -> None
    email = customer |> Option.map (fun c -> str c "email") |> Option.defaultValue ""
    customerName = customer |> Option.map (fun c -> str c "name") |> Option.defaultValue ""
    shipping = shipping
    amountTotal = match o.TryGetProperty "amount_total" with | true, v when v.ValueKind = JsonValueKind.Number -> v.GetInt64() | _ -> 0L
    currency = str o "currency"
    paymentIntent = str o "payment_intent" }

/// The event in a webhook's body.
let parseEvent (payload : string) : Result<Event, string> =
  try
    use doc = JsonDocument.Parse payload
    let root = doc.RootElement
    let kind = str root "type"
    let o = child root "data" |> Option.bind (fun d -> child d "object")
    match kind, o with
    | "checkout.session.completed", Some o -> Ok (Completed (session o))
    | "checkout.session.async_payment_succeeded", Some o -> Ok (Completed (session o))
    | "checkout.session.expired", Some o -> Ok (Expired (session o))
    | other, _ -> Ok (Other other)
  with e -> Error ("not a Stripe event: " + e.Message)

// Checkout

let private http = new HttpClient(Timeout = TimeSpan.FromSeconds 20.)

/// Creates a Checkout session from its form fields (Stripe's bracket
/// notation); its id and the address of its payment page.
let createSession (apiBase : string) (secretKey : string) (idempotencyKey : string) (fields : (string * string) list) =
  async {
    use request = new HttpRequestMessage(HttpMethod.Post, apiBase.TrimEnd('/') + "/v1/checkout/sessions")
    request.Headers.Authorization <- AuthenticationHeaderValue("Bearer", secretKey)
    request.Headers.Add("Idempotency-Key", idempotencyKey)
    request.Content <- new FormUrlEncodedContent(fields |> List.map (fun (k, v) -> Collections.Generic.KeyValuePair(k, v)))
    try
      use! response = http.SendAsync request |> Async.AwaitTask
      let! body = response.Content.ReadAsStringAsync() |> Async.AwaitTask
      use doc = JsonDocument.Parse body
      let root = doc.RootElement
      if response.IsSuccessStatusCode then return Ok (str root "id", str root "url")
      else
        let message = child root "error" |> Option.map (fun e -> str e "message") |> Option.defaultValue body
        return Error (sprintf "Stripe answered %d: %s" (int response.StatusCode) message)
    with e -> return Error ("Stripe could not be reached: " + e.Message)
  }

/// The payment's page on Stripe's dashboard.
let dashboardUrl (testMode : bool) (paymentIntent : string) =
  sprintf "https://dashboard.stripe.com/%spayments/%s" (if testMode then "test/" else "") paymentIntent