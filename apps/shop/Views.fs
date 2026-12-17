/// The shop's pages, as HTML.
module Shop.Views

open System
open System.Net
open Shop.Data

let enc (text : string) = WebUtility.HtmlEncode(if isNull text then "" else text)

/// Only colours like #0f766e go into the page's style.
let private accent (s : Settings) =
  if Text.RegularExpressions.Regex.IsMatch(s.accent, "^#[0-9a-fA-F]{3,8}$") then s.accent else "#0f766e"

let private css = """
*{box-sizing:border-box}body{margin:0;font:16px/1.55 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif;color:#1c1917;background:#fafaf9}
a{color:var(--accent)}img{max-width:100%;display:block}
header{background:#fff;border-bottom:1px solid #e7e5e4}
.bar{max-width:1080px;margin:0 auto;padding:14px 20px;display:flex;align-items:center;justify-content:space-between;gap:16px}
.brand{font-weight:800;font-size:20px;color:#1c1917;text-decoration:none}
.cartlink{text-decoration:none;font-weight:600}
main{max-width:1080px;margin:0 auto;padding:28px 20px 60px}
h1{font-size:30px;line-height:1.2;margin:0 0 6px}h2{font-size:20px;margin:28px 0 10px}
.lede{color:#57534e;margin:0 0 26px}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(220px,1fr));gap:22px}
.card{background:#fff;border:1px solid #e7e5e4;border-radius:12px;overflow:hidden;text-decoration:none;color:inherit;display:flex;flex-direction:column}
.card:hover{border-color:var(--accent)}
.thumb{aspect-ratio:1/1;background:#f5f5f4;display:flex;align-items:center;justify-content:center;color:#a8a29e;overflow:hidden}
.thumb img{width:100%;height:100%;object-fit:cover}
.card .info{padding:12px 14px}.card .name{font-weight:600}.muted{color:#78716c}.small{font-size:14px}
.product{display:grid;grid-template-columns:minmax(0,1.1fr) minmax(0,1fr);gap:36px}
@media(max-width:760px){.product{grid-template-columns:1fr}}
.gallery .main{aspect-ratio:1/1;border-radius:12px;overflow:hidden;background:#f5f5f4}.gallery .main img{width:100%;height:100%;object-fit:cover}
.thumbs{display:flex;gap:8px;margin-top:10px;flex-wrap:wrap}.thumbs img{width:64px;height:64px;object-fit:cover;border-radius:8px;cursor:pointer;border:2px solid transparent}
.price{font-size:22px;font-weight:700;margin:8px 0 18px}
.desc{white-space:pre-line;color:#44403c}
button,.btn{display:inline-flex;align-items:center;justify-content:center;gap:6px;font:inherit;font-weight:600;cursor:pointer;background:var(--accent);color:#fff;border:1px solid var(--accent);border-radius:9px;padding:10px 18px;text-decoration:none}
button.quiet,.btn.quiet{background:#fff;color:#1c1917;border-color:#d6d3d1}button.danger{background:#b91c1c;border-color:#b91c1c}
button:disabled{opacity:.5;cursor:not-allowed}
input,select,textarea{font:inherit;padding:9px 11px;border:1px solid #d6d3d1;border-radius:8px;background:#fff;width:100%}
label{display:block;font-weight:600;font-size:14px;margin:12px 0 4px}
.row{display:flex;gap:10px;align-items:center;flex-wrap:wrap}
table{width:100%;border-collapse:collapse;background:#fff;border:1px solid #e7e5e4;border-radius:12px;overflow:hidden}
th,td{text-align:left;padding:10px 12px;border-bottom:1px solid #f0efed;vertical-align:middle}th{font-size:13px;color:#78716c;font-weight:600}
td.num,th.num{text-align:right}
.panel{background:#fff;border:1px solid #e7e5e4;border-radius:12px;padding:18px 20px;margin-bottom:18px}
.flash{padding:10px 14px;border-radius:9px;margin-bottom:16px;background:#fef3c7}.flash.ok{background:#dcfce7}
.pill{display:inline-block;padding:2px 9px;border-radius:999px;font-size:13px;font-weight:600;background:#f5f5f4}
.pill.paid{background:#dcfce7}.pill.shipped{background:#dbeafe}.pill.pending{background:#fef3c7}
.tabs{display:flex;gap:4px;border-bottom:1px solid #e7e5e4;margin-bottom:20px;flex-wrap:wrap}.tabs a{padding:8px 12px;text-decoration:none;color:#57534e;border-bottom:2px solid transparent}
.tabs a.on{color:#1c1917;border-color:var(--accent);font-weight:600}
pre{background:#1c1917;color:#f5f5f4;padding:12px 14px;border-radius:9px;overflow:auto;font-size:13px}
footer{color:#a8a29e;font-size:13px;text-align:center;padding:30px}
"""

let page (s : Settings) (title : string) (cartCount : int option) (body : string) =
  let cart =
    match cartCount with
    | Some n -> sprintf """<a class="cartlink" href="/cart">Cart%s</a>""" (if n > 0 then sprintf " (%d)" n else "")
    | None -> """<span><a class="cartlink" href="/admin">Admin</a> · <a class="cartlink" href="/">Shop</a></span>"""
  sprintf """<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>%s</title><meta name="description" content="%s"><style>:root{--accent:%s}%s</style></head>
<body><header><div class="bar"><a class="brand" href="/">%s</a>%s</div></header>
<main>%s</main>
<footer>%s · payments by Stripe</footer></body></html>"""
    (enc (if title = s.name then s.name else title + " · " + s.name)) (enc s.tagline) (accent s) css (enc s.name) cart body (enc s.name)

let flash (kind : string) (message : string option) =
  match message with
  | Some m when m <> "" -> sprintf """<div class="flash %s">%s</div>""" kind (enc m)
  | _ -> ""

let imageUrl (bucket : Config.Bucket option) (i : Image) =
  match bucket with
  | Some b -> b.publicUrl + "/" + (i.key.Split('/') |> Array.map Uri.EscapeDataString |> String.concat "/")
  | None -> ""

let private picture (bucket : Config.Bucket option) (image : Image option) =
  match image, bucket with
  | Some i, Some _ -> sprintf """<img src="%s" alt="%s" loading="lazy">""" (enc (imageUrl bucket (i))) (enc i.alt)
  | _ -> """<span>No picture yet</span>"""

// Storefront

let closed (s : Settings) =
  page s s.name None (sprintf """<h1>Opening soon</h1><p class="lede">%s is getting ready. Come back shortly.</p>
<p class="small muted">Is this your shop? Finish its setup at <a href="/admin">/admin</a>.</p>""" (enc s.name))

let home (s : Settings) (bucket : Config.Bucket option) (cards : Card list) (cartCount : int) =
  let grid =
    match cards with
    | [] -> """<p class="muted">Nothing for sale yet.</p>"""
    | cs ->
      cs |> List.map (fun c ->
        sprintf """<a class="card" href="/p/%s"><div class="thumb">%s</div><div class="info"><div class="name">%s</div><div class="muted">%s%s</div></div></a>"""
          (enc c.product.slug) (picture bucket c.image) (enc c.product.name) (enc (Config.money s.currency c.from))
          (if c.inStock then "" else " · sold out"))
      |> String.concat "\n"
      |> sprintf """<div class="grid">%s</div>"""
  page s s.name (Some cartCount) (sprintf """<h1>%s</h1><p class="lede">%s</p>%s""" (enc s.name) (enc s.tagline) grid)

let product (s : Settings) (bucket : Config.Bucket option) (p : Product) (variants : Variant list) (images : Image list) (cartCount : int) (message : string option) =
  let gallery =
    match images, bucket with
    | first :: _, Some _ ->
      let thumbs =
        if images.Length < 2 then ""
        else
          images
          |> List.map (fun i -> sprintf """<img src="%s" alt="%s" onclick="document.getElementById('main').src=this.src">""" (enc (imageUrl bucket i)) (enc i.alt))
          |> String.concat ""
          |> sprintf """<div class="thumbs">%s</div>"""
      sprintf """<div class="gallery"><div class="main"><img id="main" src="%s" alt="%s"></div>%s</div>""" (enc (imageUrl bucket first)) (enc first.alt) thumbs
    | _ -> """<div class="gallery"><div class="main thumb"><span>No picture yet</span></div></div>"""
  let available (v : Variant) = v.stock |> Option.forall (fun n -> n > 0L)
  let choice =
    match variants with
    | [ v ] -> sprintf """<input type="hidden" name="variant" value="%d">""" v.id
    | vs ->
      vs
      |> List.map (fun v ->
        sprintf """<option value="%d"%s>%s · %s%s</option>""" v.id (if available v then "" else " disabled")
          (enc (if v.name = "" then "Standard" else v.name)) (enc (Config.money s.currency (priceOf p v))) (if available v then "" else " (sold out)"))
      |> String.concat ""
      |> sprintf """<label for="variant">Option</label><select id="variant" name="variant">%s</select>"""
  let anyAvailable = variants |> List.exists available
  let prices = variants |> List.map (priceOf p) |> List.distinct
  let priceText =
    match prices with
    | [ one ] -> Config.money s.currency one
    | many -> "From " + Config.money s.currency (List.min many)
  page s p.name (Some cartCount) (sprintf """%s<div class="product">%s<div>
<h1>%s</h1><div class="price">%s</div>
<form method="post" action="/cart/add">%s
<div class="row" style="margin-top:14px"><input type="number" name="quantity" value="1" min="1" max="%d" aria-label="Quantity" style="width:90px">
<button%s>%s</button></div></form>
<p class="desc">%s</p></div></div>"""
    (flash "" message) gallery (enc p.name) (enc priceText) choice Cart.maxQuantity
    (if anyAvailable then "" else " disabled") (if anyAvailable then "Add to cart" else "Sold out") (enc p.description))

let cart (s : Settings) (items : Item list) (message : string option) =
  let body =
    match items with
    | [] -> """<p class="muted">Your cart is empty. <a href="/">Keep shopping</a>.</p>"""
    | items ->
      let subtotal = items |> List.sumBy (fun i -> i.unit * int64 i.quantity)
      let rows =
        items
        |> List.map (fun i ->
          sprintf """<tr><td><a href="/p/%s">%s</a></td><td class="num">%s</td>
<td class="num"><form method="post" action="/cart/set" class="row" style="justify-content:flex-end"><input type="hidden" name="variant" value="%d"><input type="number" name="quantity" value="%d" min="0" max="%d" aria-label="Quantity" style="width:76px"><button class="quiet">Update</button></form></td>
<td class="num">%s</td></tr>"""
            (enc i.product.slug) (enc (label i)) (enc (Config.money s.currency i.unit)) i.variant.id i.quantity Cart.maxQuantity
            (enc (Config.money s.currency (i.unit * int64 i.quantity))))
        |> String.concat ""
      let shippingNote =
        match s.freeOver with
        | Some over when subtotal >= over -> "Shipping is free."
        | Some over when s.shipping > 0L -> sprintf "Shipping %s; free from %s." (Config.money s.currency s.shipping) (Config.money s.currency over)
        | _ when s.shipping > 0L -> sprintf "Shipping %s." (Config.money s.currency s.shipping)
        | _ -> "Shipping is free."
      sprintf """<table><thead><tr><th>Item</th><th class="num">Price</th><th class="num">Quantity</th><th class="num">Total</th></tr></thead><tbody>%s</tbody>
<tfoot><tr><td colspan="3" class="num"><strong>Subtotal</strong></td><td class="num"><strong>%s</strong></td></tr></tfoot></table>
<p class="muted small">%s Set a quantity to 0 to remove an item.</p>
<form method="post" action="/checkout"><button>Check out</button></form>"""
        rows (enc (Config.money s.currency subtotal)) (enc shippingNote)
  page s "Cart" (Some (items |> List.sumBy (fun i -> i.quantity))) (sprintf """<h1>Your cart</h1>%s%s""" (flash "" message) body)

let thanks (s : Settings) (order : Order option) =
  let text =
    match order with
    | Some o -> sprintf """<p class="lede">Order #%d is in. Stripe emails your receipt%s, and we'll get it on its way.</p>""" o.id (if o.email <> "" then " to " + enc o.email else "")
    | None -> """<p class="lede">Your order is in. Stripe emails your receipt.</p>"""
  page s "Thank you" (Some 0) (sprintf """<h1>Thank you!</h1>%s<p><a href="/">Back to the shop</a></p>""" text)

// Admin

let adminPage (s : Settings) (title : string) (tab : string) (body : string) =
  let link href name = sprintf """<a href="%s"%s>%s</a>""" href (if name = tab then " class=\"on\"" else "") name
  let tabs =
    sprintf """<nav class="tabs">%s%s%s%s<span style="flex:1"></span><form method="post" action="/admin/signout"><button class="quiet" style="padding:6px 12px">Sign out</button></form></nav>"""
      (link "/admin" "Orders") (link "/admin/products" "Products") (link "/admin/settings" "Settings") (link "/admin/setup" "Setup")
  page s title None (sprintf """<h1>%s</h1>%s%s""" (enc title) tabs body)

let signIn (s : Settings) (message : string option) =
  page s "Admin" None (sprintf """<h1>Admin</h1>%s<div class="panel" style="max-width:420px">
<form method="post" action="/admin/signin"><label for="password">Password</label><input id="password" type="password" name="password" required autofocus autocomplete="current-password">
<p class="muted small">The ADMIN_PASSWORD secret of this app.</p><button>Sign in</button></form></div>""" (flash "" message))

/// What is left to set up, with where each value comes from.
let checklist (baseUrl : string) =
  let item (secret : Config.Secret) =
    let isSet = (Config.get secret.name).IsSome
    sprintf """<tr><td>%s</td><td><code>%s</code>%s</td><td class="small">%s</td></tr>"""
      (if isSet then "✅" elif secret.required then "❌" else "◻️") (enc secret.name) (if secret.required then " <span class=\"muted small\">required</span>" else "") (enc secret.purpose)
  let rows = Config.secrets |> List.map item |> String.concat ""
  let cors =
    String.concat "\n"
      [ "["; "  {"; sprintf "    \"AllowedOrigins\": [\"%s\"]," baseUrl; "    \"AllowedMethods\": [\"PUT\"],"
        "    \"AllowedHeaders\": [\"content-type\"],"; "    \"MaxAgeSeconds\": 3600"; "  }"; "]" ]
  sprintf """<div class="panel"><h2 style="margin-top:0">1. Secrets</h2>
<p>Set these in the app's <strong>Secrets</strong> tab on the Suave apps dashboard. The shop opens when the required ones are set; it restarts by itself when a secret changes.</p>
<table><thead><tr><th></th><th>Secret</th><th>What it is</th></tr></thead><tbody>%s</tbody></table></div>
<div class="panel"><h2 style="margin-top:0">2. Stripe webhook</h2>
<p>In Stripe → Developers → Webhooks, add an endpoint at</p><pre>%s/stripe/webhook</pre>
<p>with the events <code>checkout.session.completed</code>, <code>checkout.session.async_payment_succeeded</code> and <code>checkout.session.expired</code>. Its signing secret is <code>STRIPE_WEBHOOK_SECRET</code>. Start with test keys: Stripe's test card 4242 4242 4242 4242 pays without charging anyone.</p></div>
<div class="panel"><h2 style="margin-top:0">3. Image bucket (optional)</h2>
<p>Any S3-compatible bucket works: Cloudflare R2, Backblaze B2, OVH, AWS S3. Make it publicly readable (or put a CDN in front, and give that address as <code>IMAGES_URL</code>), and let this shop upload to it from the browser with this CORS rule:</p><pre>%s</pre>
<p class="muted small">Without a bucket the shop works, with no pictures.</p></div>"""
    rows (enc baseUrl) (enc cors)

let setup (s : Settings) (baseUrl : string) (signedIn : bool) =
  let body = checklist baseUrl
  if signedIn then adminPage s "Setup" "Setup" body
  else page s "Set up your shop" None (sprintf """<h1>Set up your shop</h1><p class="lede">A few secrets and it's open.</p>%s""" body)

let statusPill (status : string) = sprintf """<span class="pill %s">%s</span>""" (enc status) (enc status)

let orders (s : Settings) (status : string option) (counts : Map<string, int64>) (orders : Order list) =
  let count k = counts.TryFind k |> Option.defaultValue 0L
  let filter (key : string option) (name : string) (n : int64) =
    let href = match key with Some k -> "/admin?status=" + k | None -> "/admin"
    sprintf """<a class="btn%s" href="%s" style="padding:6px 12px">%s · %d</a>""" (if key = status then "" else " quiet") href name n
  let filters =
    sprintf """<div class="row" style="margin-bottom:14px">%s%s%s%s</div>"""
      (filter None "To ship and shipped" (count "paid" + count "shipped")) (filter (Some "paid") "To ship" (count "paid"))
      (filter (Some "shipped") "Shipped" (count "shipped")) (filter (Some "pending") "In checkout" (count "pending"))
  let rows =
    match orders with
    | [] -> """<p class="muted">No orders here yet.</p>"""
    | os ->
      os
      |> List.map (fun o ->
        sprintf """<tr><td><a href="/admin/orders/%d">#%d</a></td><td>%s</td><td>%s</td><td>%s</td><td class="num">%s</td></tr>"""
          o.id o.id (o.created.ToString("yyyy-MM-dd HH:mm")) (enc (if o.name <> "" then o.name else o.email)) (statusPill o.status)
          (enc (Config.money o.currency o.total)))
      |> String.concat ""
      |> sprintf """<table><thead><tr><th>Order</th><th>Placed (UTC)</th><th>Customer</th><th>Status</th><th class="num">Total</th></tr></thead><tbody>%s</tbody></table>"""
  adminPage s "Orders" "Orders" (filters + rows)

let order (s : Settings) (o : Order) (items : OrderItem list) (testMode : bool) =
  let lines =
    items
    |> List.map (fun i ->
      sprintf """<tr><td>%s%s</td><td class="num">%d</td><td class="num">%s</td></tr>"""
        (enc i.productName) (if i.variantName = "" then "" else " (" + enc i.variantName + ")") i.quantity (enc (Config.money o.currency (i.unit * i.quantity))))
    |> String.concat ""
  let ship =
    if o.status = "paid" then sprintf """<form method="post" action="/admin/orders/%d/shipped"><button>Mark shipped</button></form>""" o.id
    else ""
  let stripe =
    if o.payment <> "" then sprintf """<a class="btn quiet" href="%s" target="_blank" rel="noopener">See the payment on Stripe</a>""" (enc (Stripe.dashboardUrl testMode o.payment))
    else ""
  adminPage s (sprintf "Order #%d" o.id) "Orders" (sprintf """<div class="panel"><div class="row" style="justify-content:space-between">%s<span class="muted">Placed %s UTC%s</span></div>
<h2>Ship to</h2><p style="white-space:pre-line">%s</p><p>%s</p>
<h2>Items</h2><table><thead><tr><th>Item</th><th class="num">Quantity</th><th class="num">Total</th></tr></thead><tbody>%s</tbody>
<tfoot><tr><td colspan="2" class="num"><strong>Paid, with shipping and tax</strong></td><td class="num"><strong>%s</strong></td></tr></tfoot></table>
<div class="row" style="margin-top:16px">%s%s</div></div>
<p class="muted small">Refunds are made on Stripe.</p>"""
    (statusPill o.status) (o.created.ToString("yyyy-MM-dd HH:mm"))
    (match o.shipped with Some t -> ", shipped " + t.ToString("yyyy-MM-dd") | None -> "")
    (enc (if o.address = "" then "No address (none was asked)" else o.address))
    (if o.email = "" then "" else sprintf """<a href="mailto:%s">%s</a>""" (enc o.email) (enc o.email))
    lines (enc (Config.money o.currency o.total)) ship stripe)

let productsList (s : Settings) (bucket : Config.Bucket option) (cards : Card list) (message : string option) =
  let rows =
    cards
    |> List.map (fun c ->
      sprintf """<tr><td style="width:56px"><div class="thumb" style="width:48px;height:48px;border-radius:6px">%s</div></td><td><a href="/admin/products/%d">%s</a>%s</td><td class="num">%s</td>
<td class="num"><form method="post" action="/admin/products/%d/move" class="row" style="justify-content:flex-end;gap:4px"><button class="quiet" name="by" value="-1" title="Move up" style="padding:4px 10px">↑</button><button class="quiet" name="by" value="1" title="Move down" style="padding:4px 10px">↓</button></form></td></tr>"""
        (picture bucket c.image) c.product.id (enc c.product.name) (if c.product.active then "" else " <span class=\"pill\">hidden</span>")
        (enc (Config.money s.currency c.from)) c.product.id)
    |> String.concat ""
  adminPage s "Products" "Products" (sprintf """%s<div class="panel"><form method="post" action="/admin/products" class="row">
<input name="name" placeholder="Product name" required style="flex:2 1 220px" aria-label="Product name"><input name="price" placeholder="Price, e.g. 19.99" required style="flex:1 1 120px" aria-label="Price">
<button>Add product</button></form><p class="muted small" style="margin:8px 0 0">New products are hidden until you show them.</p></div>
%s"""
    (flash "ok" message)
    (if cards.IsEmpty then """<p class="muted">No products yet.</p>"""
     else sprintf """<table><thead><tr><th></th><th>Product</th><th class="num">Price</th><th class="num">Order</th></tr></thead><tbody>%s</tbody></table>""" rows))

let productEdit (s : Settings) (bucket : Config.Bucket option) (p : Product) (variants : Variant list) (images : Image list) (message : string option) =
  let amount (a : int64) = Config.amountText s.currency a
  let variantRows =
    variants
    |> List.map (fun v ->
      sprintf """<tr><td colspan="5"><form method="post" action="/admin/variants/%d" class="row">
<input name="name" value="%s" placeholder="Standard" aria-label="Option name" style="flex:2 1 140px">
<input name="sku" value="%s" placeholder="SKU" aria-label="SKU" style="flex:1 1 90px">
<input name="price" value="%s" placeholder="%s" aria-label="Price" style="flex:1 1 90px">
<input name="stock" value="%s" placeholder="unlimited" aria-label="Stock" style="flex:1 1 90px">
<button class="quiet">Save</button>%s</form></td></tr>"""
        v.id (enc v.name) (enc v.sku) (v.price |> Option.map amount |> Option.defaultValue "") (enc (amount p.price))
        (v.stock |> Option.map string |> Option.defaultValue "")
        (if variants.Length > 1 then sprintf """<button class="quiet" formaction="/admin/variants/%d/delete" onclick="return confirm('Delete this option?')">Delete</button>""" v.id else ""))
    |> String.concat ""
  let imageList =
    images
    |> List.mapi (fun i im ->
      sprintf """<div style="width:120px"><div class="thumb" style="width:120px;height:120px;border-radius:8px">%s</div>
<form method="post" action="/admin/images/%d/delete" class="row" style="gap:4px;margin-top:6px">%s<button class="quiet" style="padding:4px 10px" onclick="return confirm('Delete this picture?')">Delete</button></form></div>"""
        (picture bucket (Some im)) im.id (if i > 0 then sprintf """<button class="quiet" style="padding:4px 10px" formaction="/admin/images/%d/first">First</button>""" im.id else ""))
    |> String.concat ""
  let upload =
    match bucket with
    | None -> """<p class="muted small">Set up an image bucket (see <a href="/admin/setup">Setup</a>) to add pictures.</p>"""
    | Some _ ->
      sprintf """<div class="row" style="margin-top:12px"><input type="file" id="file" accept="image/*" multiple style="flex:1 1 240px"><button class="quiet" id="upload" type="button">Upload</button><span id="uploadStatus" class="muted small"></span></div>
<script>
document.getElementById('upload').onclick = async () => {
  const files = document.getElementById('file').files, status = document.getElementById('uploadStatus');
  for (const f of files) {
    status.textContent = 'Uploading ' + f.name + '…';
    const signed = await fetch('/admin/products/%d/images/sign', { method: 'POST', headers: { 'content-type': 'application/x-www-form-urlencoded' }, body: new URLSearchParams({ name: f.name }) }).then(r => r.json());
    if (!signed.url) { status.textContent = signed.error || 'Could not upload'; return; }
    const put = await fetch(signed.url, { method: 'PUT', headers: { 'content-type': f.type || 'application/octet-stream' }, body: f });
    if (!put.ok) { status.textContent = 'The bucket refused the upload (' + put.status + '): check its CORS rule on the Setup page.'; return; }
    await fetch('/admin/products/%d/images', { method: 'POST', headers: { 'content-type': 'application/x-www-form-urlencoded' }, body: new URLSearchParams({ key: signed.key, alt: f.name.replace(/\.[^.]+$/, '') }) });
  }
  location.reload();
};
</script>""" p.id p.id
  adminPage s p.name "Products" (sprintf """%s<p><a href="/admin/products">← Products</a> · <a href="/p/%s" target="_blank">See it in the shop</a></p>
<div class="panel"><form method="post" action="/admin/products/%d">
<label for="name">Name</label><input id="name" name="name" value="%s" required>
<label for="slug">Address</label><div class="row"><span class="muted">/p/</span><input id="slug" name="slug" value="%s" required pattern="[a-z0-9-]+" style="flex:1"></div>
<label for="price">Price</label><input id="price" name="price" value="%s" required style="max-width:200px">
<label for="description">Description</label><textarea id="description" name="description" rows="6">%s</textarea>
<label class="row" style="font-weight:600"><input type="checkbox" name="active" style="width:auto"%s> Shown in the shop</label>
<div class="row" style="margin-top:14px;justify-content:space-between"><button>Save</button>
<button class="danger" formaction="/admin/products/%d/delete" onclick="return confirm('Delete %s? Orders keep their copy of it.')">Delete product</button></div></form></div>
<div class="panel"><h2 style="margin-top:0">Options and stock</h2>
<p class="muted small">Each option (a size, a colour) has its own stock; leave stock empty for unlimited, and price empty for the product's price.</p>
<table><tbody>%s</tbody></table>
<form method="post" action="/admin/products/%d/variants" class="row" style="margin-top:10px"><input name="name" placeholder="New option, e.g. Large" required style="flex:1 1 200px" aria-label="New option"><button class="quiet">Add option</button></form></div>
<div class="panel"><h2 style="margin-top:0">Pictures</h2><div class="row" style="align-items:flex-start;gap:14px">%s</div>%s</div>"""
    (flash "ok" message) (enc p.slug) p.id (enc p.name) (enc p.slug) (enc (amount p.price)) (enc p.description)
    (if p.active then " checked" else "") p.id (enc (p.name.Replace("'", ""))) variantRows p.id imageList upload)

let settingsPage (s : Settings) (message : string option) =
  let field (name : string) (labelText : string) (value : string) (hint : string) =
    sprintf """<label for="%s">%s</label><input id="%s" name="%s" value="%s"><p class="muted small" style="margin:4px 0 0">%s</p>""" name labelText name name (enc value) hint
  adminPage s "Settings" "Settings" (sprintf """%s<div class="panel"><form method="post" action="/admin/settings">
%s%s%s%s%s%s%s%s
<div style="margin-top:16px"><button>Save settings</button></div></form></div>"""
    (flash "ok" message)
    (field "name" "Shop name" s.name "")
    (field "tagline" "Tagline" s.tagline "Under the name on the home page, and in search results.")
    (field "currency" "Currency" s.currency "A three-letter code Stripe takes: usd, eur, gbp, jpy… Prices are not converted when you change it.")
    (field "countries" "Ship to" (String.concat ", " s.countries) "Two-letter country codes, e.g. US, CA, GB. Empty: no shipping address is asked.")
    (field "shipping" "Shipping rate" (Config.amountText s.currency s.shipping) "A flat rate per order; 0 for free shipping.")
    (field "free_over" "Free shipping from" (s.freeOver |> Option.map (Config.amountText s.currency) |> Option.defaultValue "") "A subtotal from which shipping is free; empty: never.")
    (field "accent" "Colour" s.accent "The shop's accent colour, e.g. #0f766e.")
    (field "owner_email" "Order emails to" s.ownerEmail "Where each new order is emailed, when SMTP is set up (see Setup)."))