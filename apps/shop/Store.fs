/// The storefront: products, the cart, checkout on Stripe, and Stripe's webhook.
module Shop.Store

open System
open System.Text
open Suave
open Suave.Filters
open Suave.Operators
open Suave.Cookie
open Shop.Data

/// The shop's own address, as visitors reach it (the platform's proxy says how).
let baseUrl (ctx : HttpContext) =
  let header (name : string) = match ctx.request.header name with Choice1Of2 v when v <> "" -> Some (v.Split(',').[0].Trim()) | _ -> None
  let host = header "x-forwarded-host" |> Option.orElse (header "host") |> Option.defaultValue "localhost"
  let scheme = header "x-forwarded-proto" |> Option.defaultValue "http"
  sprintf "%s://%s" scheme host

let form (name : string) (r : HttpRequest) = match r.formData name with Choice1Of2 v -> v.Trim() | _ -> ""

let cartOf (ctx : HttpContext) =
  match ctx.request.cookies.TryFind Cart.cookieName with
  | Some c -> Cart.parse c.value
  | None -> []

let setCart (ctx : HttpContext) (lines : Cart.Line list) : WebPart =
  setCookie
    { HttpCookie.createKV Cart.cookieName (Cart.render lines) with
        path = Some "/"; httpOnly = true; secure = (baseUrl ctx).StartsWith "https:"; sameSite = Some Lax
        expires = Some (DateTimeOffset.UtcNow.AddDays 30.) }

/// The page `f` makes once the shop is set up; before, "opening soon".
let private whenOpen (f : Settings -> HttpContext -> Async<HttpContext option>) : WebPart =
  fun ctx -> async {
    let! s = settings ()
    if Config.isOpen () then return! f s ctx
    else return! ((Views.closed s) >=> Writers.setStatus HTTP_503) ctx }

let private home : WebPart =
  whenOpen (fun s ctx -> async {
    let! cards = products true
    return! (Views.home s (Config.bucket ()) cards (Cart.count (cartOf ctx))) ctx })

let private product (slug : string) : WebPart =
  whenOpen (fun s ctx -> async {
    match! productBySlug slug with
    | Some (p, variants, images) when p.active ->
      let message = match ctx.request.queryParam "added" with Choice1Of2 _ -> Some "Added to your cart." | _ -> None
      return! (Views.product s (Config.bucket ()) p variants images (Cart.count (cartOf ctx)) message) ctx
    | _ -> return! RequestErrors.NOT_FOUND "No such product." ctx })

let private quantityOf (r : HttpRequest) = match Int32.TryParse(form "quantity" r) with | true, q -> q | _ -> 1

let private addToCart : WebPart =
  fun ctx ->
    let r = ctx.request
    match Int64.TryParse(form "variant" r) with
    | true, variant -> (setCart ctx (Cart.add variant (max 1 (quantityOf r)) (cartOf ctx)) >=> Redirection.FOUND "/cart") ctx
    | _ -> RequestErrors.BAD_REQUEST "Choose an option." ctx

let private setQuantity : WebPart =
  fun ctx ->
    let r = ctx.request
    match Int64.TryParse(form "variant" r) with
    | true, variant -> (setCart ctx (Cart.set variant (quantityOf r) (cartOf ctx)) >=> Redirection.FOUND "/cart") ctx
    | _ -> Redirection.FOUND "/cart" ctx

let private showCart (message : string option) : WebPart =
  whenOpen (fun s ctx -> async {
    let! items = Data.price (cartOf ctx)
    return! (Views.cart s items message) ctx })

/// The Checkout session's fields for the order.
let checkoutFields (s : Settings) (bucket : Config.Bucket option) (baseUrl : string) (order : int64) (items : Item list) (now : DateTimeOffset) =
  let subtotal = items |> List.sumBy (fun i -> i.unit * int64 i.quantity)
  let shipping = match s.freeOver with Some over when subtotal >= over -> 0L | _ -> s.shipping
  [ yield "mode", "payment"
    yield "success_url", baseUrl + "/thanks?session={CHECKOUT_SESSION_ID}"
    yield "cancel_url", baseUrl + "/cart"
    yield "client_reference_id", string order
    yield "metadata[order]", string order
    // Stripe keeps a session open for at least 30 minutes; the reservation lasts as long.
    yield "expires_at", string ((now + TimeSpan.FromMinutes 31.).ToUnixTimeSeconds())
    yield "allow_promotion_codes", "true"
    for n, i in List.indexed items do
      let p = sprintf "line_items[%d]" n
      yield p + "[quantity]", string i.quantity
      yield p + "[price_data][currency]", s.currency
      yield p + "[price_data][unit_amount]", string i.unit
      yield p + "[price_data][product_data][name]", label i
      match i.image, bucket with
      | Some image, Some _ -> yield p + "[price_data][product_data][images][0]", Views.imageUrl bucket image
      | _ -> ()
    for n, c in List.indexed s.countries do
      yield sprintf "shipping_address_collection[allowed_countries][%d]" n, c
    if not s.countries.IsEmpty then
      yield "shipping_options[0][shipping_rate_data][type]", "fixed_amount"
      yield "shipping_options[0][shipping_rate_data][display_name]", (if shipping = 0L then "Free shipping" else "Shipping")
      yield "shipping_options[0][shipping_rate_data][fixed_amount][amount]", string shipping
      yield "shipping_options[0][shipping_rate_data][fixed_amount][currency]", s.currency ]

/// Whether Stripe has said this account turns on Managed Payments by default.
/// Newer accounts do, and Managed Payments (Stripe as the seller of record)
/// refuses the shipping fields a shop of goods needs. Learned from Stripe's
/// answer rather than always sent: accounts without the feature may not
/// know the parameter.
let mutable private managedPaymentsByDefault = false

/// Creates the order's Checkout session. If Stripe refuses it because Managed
/// Payments is on by default, it asks again with Managed Payments off for the
/// session, and does so from the start for every later checkout.
let private createSession (order : int64) (fields : (string * string) list) =
  async {
    let send (managedOff : bool) =
      let extra = if managedOff then [ "managed_payments[enabled]", "false" ] else []
      // A refused request leaves nothing behind on Stripe, but the retry still gets its own key.
      let key = sprintf "order-%d%s" order (if managedOff then "-unmanaged" else "")
      Stripe.createSession (Config.stripeApi ()) (Config.stripeKey ()) key (fields @ extra)
    let shipping = fields |> List.exists (fun (k, _) -> k.StartsWith "shipping_")
    if shipping && managedPaymentsByDefault then return! send true
    else
      match! send false with
      | Error e when shipping && e.Contains "Managed Payments" ->
        managedPaymentsByDefault <- true
        eprintfn "checkout: this Stripe account has Managed Payments on by default, which takes no shipping address; the shop turns it off for its checkouts"
        return! send true
      | result -> return result
  }

/// Reserves the cart's items and sends the visitor to Stripe to pay. A
/// reservation that is never paid comes back when its session expires.
let private checkout : WebPart =
  whenOpen (fun s ctx -> async {
    let! items = Data.price (cartOf ctx)
    if items.IsEmpty then return! Redirection.FOUND "/cart" ctx
    else
      // Webhooks can be missed: sessions older than this have expired on Stripe anyway.
      do! releaseStale (TimeSpan.FromMinutes 35.)
      match! reserve items s.currency with
      | Error message -> return! showCart (Some message) ctx
      | Ok order ->
        let fields = checkoutFields s (Config.bucket ()) (baseUrl ctx) order items DateTimeOffset.UtcNow
        match! createSession order fields with
        | Ok (session, url) ->
          do! attachSession order session
          return! Redirection.FOUND url ctx
        | Error e ->
          let! _ = release order "cancelled"
          eprintfn "checkout: %s" e
          return! showCart (Some "Checkout is not available right now. Please try again in a moment.") ctx })

let private thanks : WebPart =
  whenOpen (fun s ctx -> async {
    let! order =
      match ctx.request.queryParam "session" with
      | Choice1Of2 session when session <> "" -> orderBySession session
      | _ -> async { return None }
    return! (setCart ctx [] >=> (Views.thanks s order)) ctx })

/// Emails the owner about a paid order, when SMTP and an address are set.
let private notify (s : Settings) (o : Order) =
  match Config.smtp (), s.ownerEmail with
  | Some smtp, owner when owner <> "" ->
    async {
      try
        let! _, items = orderById o.id |> Async.map Option.get
        let lines = items |> List.map (fun i -> sprintf "%d × %s%s" i.quantity i.productName (if i.variantName = "" then "" else " (" + i.variantName + ")"))
        let body = String.concat "\n" ([ sprintf "Order #%d, %s, paid." o.id (Config.money o.currency o.total); "" ] @ lines @ [ ""; "Ship to:"; o.address; ""; o.email ])
        use client = new Net.Mail.SmtpClient(smtp.host, 587, EnableSsl = true, Credentials = Net.NetworkCredential(smtp.user, smtp.password))
        use message = new Net.Mail.MailMessage(smtp.from, owner, sprintf "New order #%d at %s" o.id s.name, body)
        do! client.SendMailAsync message |> Async.AwaitTask
      with e -> eprintfn "order email: %s" e.Message
    } |> Async.Start
  | _ -> ()

let private webhook : WebPart =
  fun ctx -> async {
    let payload = Encoding.UTF8.GetString ctx.request.rawForm
    let signature = match ctx.request.header "stripe-signature" with Choice1Of2 v -> v | _ -> ""
    match Stripe.verify (Config.stripeWebhookSecret ()) payload signature DateTimeOffset.UtcNow with
    | Error e -> return! RequestErrors.BAD_REQUEST e ctx
    | Ok () ->
      match Stripe.parseEvent payload with
      | Error e -> return! RequestErrors.BAD_REQUEST e ctx
      | Ok (Stripe.Completed session) ->
        match! markPaid session with
        | Some order ->
          let! s = settings ()
          notify s order
          return! Successful.OK (sprintf "order %d paid" order.id) ctx
        | None -> return! Successful.OK "nothing to do" ctx
      | Ok (Stripe.Expired session) ->
        let! released = markExpired session
        return! Successful.OK (if released then "stock released" else "nothing to do") ctx
      | Ok (Stripe.Other _) -> return! Successful.OK "ignored" ctx }

let routes : WebPart =
  choose [
    GET >=> path "/" >=> home
    GET >=> pathScan "/p/%s" product
    POST >=> path "/cart/add" >=> addToCart
    POST >=> path "/cart/set" >=> setQuantity
    GET >=> path "/cart" >=> showCart None
    POST >=> path "/checkout" >=> checkout
    GET >=> path "/thanks" >=> thanks
    POST >=> path "/stripe/webhook" >=> webhook
  ]