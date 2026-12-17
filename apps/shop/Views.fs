/// The shop's pages: Liquid templates in templates/, rendered with
/// Suave.DotLiquid from the view models here. Models hold display-ready
/// values (prices formatted, dates written out), so templates stay HTML.
///
/// Every string a template prints is HTML-encoded (see `setup`): a template
/// cannot forget to escape a product name. Never put a value inside inline
/// JavaScript, where HTML encoding does not protect it.
module Shop.Views

open System
open System.IO
open System.Net
open DotLiquid
open Suave
open Suave.Operators
open Shop.Data

/// A type to find this app's folder by.
type private Marker = class end

/// The app's own folder (templates/ and assets/ are copied beside the app).
let folder = Path.GetDirectoryName(typeof<Marker>.Assembly.Location)

/// Prepares the templates; App calls it when the app starts.
let setup () =
  Suave.DotLiquid.setRubyNamingConvention ()
  Template.RegisterValueTypeTransformer(typeof<string>, fun v -> box (WebUtility.HtmlEncode(v :?> string)))
  Suave.DotLiquid.setTemplatesDir (Path.Combine(folder, "templates"))

/// What every page shows: the shop's name and colour, the header, a message.
type Page =
  { title : string
    shop : string
    tagline : string
    accent : string
    /// The storefront's header (with the cart), or the admin's.
    storefront : bool
    cartCount : int
    /// The admin tab that is open.
    tab : string
    flash : string
    /// "" (a warning) or "ok".
    flashKind : string }

/// Only colours like #0f766e go into the page's style.
let private accent (s : Settings) =
  if Text.RegularExpressions.Regex.IsMatch(s.accent, "^#[0-9a-fA-F]{3,8}$") then s.accent else "#0f766e"

let private page (s : Settings) (title : string) =
  { title = title; shop = s.name; tagline = s.tagline; accent = accent s; storefront = true; cartCount = 0
    tab = ""; flash = ""; flashKind = "" }

let private withFlash (kind : string) (message : string option) (p : Page) =
  match message with
  | Some m when m <> "" -> { p with flash = m; flashKind = kind }
  | _ -> p

let private admin (s : Settings) (title : string) (tab : string) =
  { page s title with storefront = false; tab = tab }

/// Renders a template (its path under templates/) with `model`.
let private render (template : string) (model : 'm) : WebPart =
  fun ctx -> async {
    let! html = Suave.DotLiquid.renderPageFile (Path.Combine(folder, "templates", template)) model
    return! (Successful.OK html >=> Writers.setMimeType "text/html; charset=utf-8") ctx }

let imageUrl (bucket : Config.Bucket option) (i : Image) =
  match bucket with
  | Some b -> b.publicUrl + "/" + (i.key.Split('/') |> Array.map Uri.EscapeDataString |> String.concat "/")
  | None -> ""

// Storefront

type PageOnly = { page : Page }

let closed (s : Settings) = render "closed.liquid" { page = page s s.name }

type CardView = { slug : string; name : string; price : string; soldOut : bool; image : string; alt : string }
type HomeView = { page : Page; cards : CardView[] }

let home (s : Settings) (bucket : Config.Bucket option) (cards : Card list) (cartCount : int) =
  render "home.liquid"
    { page = { page s s.name with cartCount = cartCount }
      cards =
        [| for c in cards ->
             { slug = c.product.slug; name = c.product.name; price = Config.money s.currency c.from; soldOut = not c.inStock
               image = c.image |> Option.map (imageUrl bucket) |> Option.defaultValue ""
               alt = c.image |> Option.map (fun i -> i.alt) |> Option.defaultValue "" } |] }

type ImageView = { id : int64; url : string; alt : string }
type OptionView = { id : int64; label : string; price : string; available : bool }
type ProductView =
  { page : Page; name : string; price : string; description : string; images : ImageView[]; variants : OptionView[]
    available : bool; maxQuantity : int }

let product (s : Settings) (bucket : Config.Bucket option) (p : Product) (variants : Variant list) (images : Image list) (cartCount : int) (message : string option) =
  let available (v : Variant) = v.stock |> Option.forall (fun n -> n > 0L)
  let prices = variants |> List.map (priceOf p) |> List.distinct
  render "product.liquid"
    { page = { page s p.name with cartCount = cartCount } |> withFlash "" message
      name = p.name
      price = (match prices with [ one ] -> Config.money s.currency one | many -> "From " + Config.money s.currency (List.min many))
      description = p.description
      images = [| if bucket.IsSome then for i in images -> { id = i.id; url = imageUrl bucket i; alt = i.alt } |]
      variants =
        [| for v in variants ->
             { id = v.id; label = (if v.name = "" then "Standard" else v.name); price = Config.money s.currency (priceOf p v); available = available v } |]
      available = variants |> List.exists available
      maxQuantity = Cart.maxQuantity }

type LineView = { variant : int64; slug : string; label : string; unit : string; quantity : int; total : string }
type CartView = { page : Page; lines : LineView[]; subtotal : string; shippingNote : string; maxQuantity : int }

let cart (s : Settings) (items : Item list) (message : string option) =
  let subtotal = items |> List.sumBy (fun i -> i.unit * int64 i.quantity)
  let shippingNote =
    match s.freeOver with
    | Some over when subtotal >= over -> "Shipping is free."
    | Some over when s.shipping > 0L -> sprintf "Shipping %s; free from %s." (Config.money s.currency s.shipping) (Config.money s.currency over)
    | _ when s.shipping > 0L -> sprintf "Shipping %s." (Config.money s.currency s.shipping)
    | _ -> "Shipping is free."
  render "cart.liquid"
    { page = { page s "Cart" with cartCount = items |> List.sumBy (fun i -> i.quantity) } |> withFlash "" message
      lines =
        [| for i in items ->
             { variant = i.variant.id; slug = i.product.slug; label = label i; unit = Config.money s.currency i.unit
               quantity = i.quantity; total = Config.money s.currency (i.unit * int64 i.quantity) } |]
      subtotal = Config.money s.currency subtotal
      shippingNote = shippingNote
      maxQuantity = Cart.maxQuantity }

type ThanksView = { page : Page; order : int64; email : string }

let thanks (s : Settings) (order : Order option) =
  render "thanks.liquid"
    { page = page s "Thank you"
      order = order |> Option.map (fun o -> o.id) |> Option.defaultValue 0L
      email = order |> Option.map (fun o -> o.email) |> Option.defaultValue "" }

// Admin

let signIn (s : Settings) (message : string option) =
  render "admin/signin.liquid" ({ page = { page s "Admin" with storefront = false } |> withFlash "" message } : PageOnly)

type SecretView = { name : string; purpose : string; required : bool; set : bool }
type SetupView = { page : Page; signedIn : bool; secrets : SecretView[]; webhookUrl : string; cors : string }

/// What is left to set up, with where each value comes from.
let setupPage (s : Settings) (baseUrl : string) (signedIn : bool) =
  let cors =
    String.concat "\n"
      [ "["; "  {"; sprintf "    \"AllowedOrigins\": [\"%s\"]," baseUrl; "    \"AllowedMethods\": [\"PUT\"],"
        "    \"AllowedHeaders\": [\"content-type\"],"; "    \"MaxAgeSeconds\": 3600"; "  }"; "]" ]
  render "admin/setup.liquid"
    { page = (if signedIn then admin s "Setup" "Setup" else { page s "Set up your shop" with storefront = false })
      signedIn = signedIn
      secrets = [| for secret in Config.secrets -> { name = secret.name; purpose = secret.purpose; required = secret.required; set = (Config.get secret.name).IsSome } |]
      webhookUrl = baseUrl + "/stripe/webhook"
      cors = cors }

type FilterView = { label : string; href : string; count : int64; on : bool }
type OrderRow = { id : int64; placed : string; customer : string; status : string; total : string }
type OrdersView = { page : Page; filters : FilterView[]; orders : OrderRow[] }

let private time (t : DateTimeOffset) = t.ToString("yyyy-MM-dd HH:mm", Globalization.CultureInfo.InvariantCulture)

let orders (s : Settings) (status : string option) (counts : Map<string, int64>) (orders : Order list) =
  let count k = counts.TryFind k |> Option.defaultValue 0L
  let filter (key : string option) (label : string) (n : int64) =
    { label = label; href = (match key with Some k -> "/admin?status=" + k | None -> "/admin"); count = n; on = (key = status) }
  render "admin/orders.liquid"
    { page = admin s "Orders" "Orders"
      filters =
        [| filter None "To ship and shipped" (count "paid" + count "shipped"); filter (Some "paid") "To ship" (count "paid")
           filter (Some "shipped") "Shipped" (count "shipped"); filter (Some "pending") "In checkout" (count "pending") |]
      orders =
        [| for o in orders ->
             { id = o.id; placed = time o.created; customer = (if o.name <> "" then o.name else o.email); status = o.status
               total = Config.money o.currency o.total } |] }

type ItemView = { name : string; quantity : int64; total : string }
type OrderView =
  { page : Page; id : int64; status : string; placed : string; shipped : string; address : string; email : string
    items : ItemView[]; total : string; canShip : bool; stripeUrl : string }

let order (s : Settings) (o : Order) (items : OrderItem list) (testMode : bool) =
  render "admin/order.liquid"
    { page = admin s (sprintf "Order #%d" o.id) "Orders"
      id = o.id; status = o.status; placed = time o.created
      shipped = o.shipped |> Option.map (fun t -> t.ToString("yyyy-MM-dd", Globalization.CultureInfo.InvariantCulture)) |> Option.defaultValue ""
      address = o.address; email = o.email
      items =
        [| for i in items ->
             { name = (if i.variantName = "" then i.productName else sprintf "%s (%s)" i.productName i.variantName)
               quantity = i.quantity; total = Config.money o.currency (i.unit * i.quantity) } |]
      total = Config.money o.currency o.total
      canShip = (o.status = "paid")
      stripeUrl = (if o.payment <> "" then Stripe.dashboardUrl testMode o.payment else "") }

type ProductRow = { id : int64; name : string; hidden : bool; price : string; image : string; alt : string }
type ProductsView = { page : Page; products : ProductRow[] }

let productsList (s : Settings) (bucket : Config.Bucket option) (cards : Card list) (message : string option) =
  render "admin/products.liquid"
    { page = admin s "Products" "Products" |> withFlash "ok" message
      products =
        [| for c in cards ->
             { id = c.product.id; name = c.product.name; hidden = not c.product.active; price = Config.money s.currency c.from
               image = c.image |> Option.map (imageUrl bucket) |> Option.defaultValue ""
               alt = c.image |> Option.map (fun i -> i.alt) |> Option.defaultValue "" } |] }

type VariantRow = { id : int64; name : string; sku : string; price : string; stock : string }
type ProductEditView =
  { page : Page; id : int64; name : string; slug : string; price : string; description : string; active : bool
    variants : VariantRow[]; images : ImageView[]; hasBucket : bool }

let productEdit (s : Settings) (bucket : Config.Bucket option) (p : Product) (variants : Variant list) (images : Image list) (message : string option) =
  let amount (a : int64) = Config.amountText s.currency a
  render "admin/product.liquid"
    { page = admin s p.name "Products" |> withFlash "ok" message
      id = p.id; name = p.name; slug = p.slug; price = amount p.price; description = p.description; active = p.active
      variants =
        [| for v in variants ->
             { id = v.id; name = v.name; sku = v.sku; price = v.price |> Option.map amount |> Option.defaultValue ""
               stock = v.stock |> Option.map string |> Option.defaultValue "" } |]
      images = [| for i in images -> { ImageView.id = i.id; url = imageUrl bucket i; alt = i.alt } |]
      hasBucket = bucket.IsSome }

type FieldView = { name : string; label : string; value : string; hint : string }
type SettingsView = { page : Page; fields : FieldView[] }

let settingsPage (s : Settings) (message : string option) =
  let field name label value hint : FieldView = { name = name; label = label; value = value; hint = hint }
  render "admin/settings.liquid"
    { page = admin s "Settings" "Settings" |> withFlash "ok" message
      fields =
        [| field "name" "Shop name" s.name ""
           field "tagline" "Tagline" s.tagline "Under the name on the home page, and in search results."
           field "currency" "Currency" s.currency "A three-letter code Stripe takes: usd, eur, gbp, jpy… Prices are not converted when you change it."
           field "countries" "Ship to" (String.concat ", " s.countries) "Two-letter country codes, e.g. US, CA, GB. Empty: no shipping address is asked."
           field "shipping" "Shipping rate" (Config.amountText s.currency s.shipping) "A flat rate per order; 0 for free shipping."
           field "free_over" "Free shipping from" (s.freeOver |> Option.map (Config.amountText s.currency) |> Option.defaultValue "") "A subtotal from which shipping is free; empty: never."
           field "accent" "Colour" s.accent "The shop's accent colour, e.g. #0f766e."
           field "owner_email" "Order emails to" s.ownerEmail "Where each new order is emailed, when SMTP is set up (see Setup)." |] }