/// The shop's admin, at /admin: orders, products, settings and setup.
module Shop.Admin

open System
open System.Text.Json
open Suave
open Suave.Filters
open Suave.Operators
open Shop.Data
open Shop.Store

let private secure (ctx : HttpContext) = (baseUrl ctx).StartsWith "https:"

/// Whether the request comes from the shop's own pages: forms posted from
/// another site are refused (the session cookie is SameSite=Strict too).
let private sameOrigin (ctx : HttpContext) =
  match ctx.request.header "origin" with
  | Choice1Of2 origin when origin <> "null" -> String.Equals(origin.TrimEnd '/', baseUrl ctx, StringComparison.OrdinalIgnoreCase)
  | _ -> true

let private signedIn (f : Settings -> WebPart) : WebPart =
  fun ctx -> async {
    let! s = settings ()
    if (Config.get "ADMIN_PASSWORD").IsNone then return! html (Views.setup s (baseUrl ctx) false) ctx
    elif not (sameOrigin ctx) then return! RequestErrors.FORBIDDEN "Cross-site request refused." ctx
    elif Auth.isSignedIn ctx then return! f s ctx
    else return! Redirection.FOUND "/admin/signin" ctx }

let private note (q : string) (ctx : HttpContext) = match ctx.request.queryParam q with Choice1Of2 v -> Some v | _ -> None
let private back (url : string) (message : string) = Redirection.FOUND (sprintf "%s?note=%s" url (Uri.EscapeDataString message))

let private signInPage : WebPart =
  fun ctx -> async {
    let! s = settings ()
    if (Config.get "ADMIN_PASSWORD").IsNone then return! html (Views.setup s (baseUrl ctx) false) ctx
    else return! html (Views.signIn s None) ctx }

let private signIn : WebPart =
  fun ctx -> async {
    let! s = settings ()
    let client = Auth.client ctx
    let now = DateTimeOffset.UtcNow
    if Auth.throttled client now then return! html (Views.signIn s (Some "Too many tries. Wait a few minutes.")) ctx
    elif Auth.checkPassword (form "password" ctx.request) then
      Auth.succeeded client
      return! (Auth.signIn (secure ctx) >=> Redirection.FOUND "/admin") ctx
    else
      Auth.failed client now
      return! html (Views.signIn s (Some "That is not the password.")) ctx }

let private ordersPage (s : Settings) : WebPart =
  fun ctx -> async {
    let status = match ctx.request.queryParam "status" with Choice1Of2 v when List.contains v [ "paid"; "shipped"; "pending"; "expired" ] -> Some v | _ -> None
    let! counts = orderCounts ()
    let! list = orders status
    return! html (Views.orders s status counts list) ctx }

let private orderPage (id : int64) (s : Settings) : WebPart =
  fun ctx -> async {
    match! orderById id with
    | Some (o, items) -> return! html (Views.order s o items (Config.stripeTestMode ())) ctx
    | None -> return! RequestErrors.NOT_FOUND "No such order." ctx }

let private shipped (id : int64) (_ : Settings) : WebPart =
  fun ctx -> async {
    do! markShipped id
    return! Redirection.FOUND (sprintf "/admin/orders/%d" id) ctx }

let private productsPage (s : Settings) : WebPart =
  fun ctx -> async {
    let! cards = products false
    return! html (Views.productsList s (Config.bucket ()) cards (note "note" ctx)) ctx }

let private createProduct (s : Settings) : WebPart =
  fun ctx -> async {
    let r = ctx.request
    match form "name" r, Config.parseAmount s.currency (form "price" r) with
    | "", _ -> return! back "/admin/products" "Give the product a name." ctx
    | _, None -> return! back "/admin/products" "The price should be an amount, like 19.99." ctx
    | name, Some price ->
      let! id = Data.createProduct name price
      return! Redirection.FOUND (sprintf "/admin/products/%d" id) ctx }

let private productPage (id : int64) (s : Settings) : WebPart =
  fun ctx -> async {
    match! productById id with
    | Some (p, variants, images) -> return! html (Views.productEdit s (Config.bucket ()) p variants images (note "note" ctx)) ctx
    | None -> return! RequestErrors.NOT_FOUND "No such product." ctx }

let private slugPattern = Text.RegularExpressions.Regex "^[a-z0-9]+(-[a-z0-9]+)*$"

let private saveProduct (id : int64) (s : Settings) : WebPart =
  fun ctx -> async {
    let r = ctx.request
    let here = sprintf "/admin/products/%d" id
    match Config.parseAmount s.currency (form "price" r) with
    | None -> return! back here "The price should be an amount, like 19.99." ctx
    | Some _ when not (slugPattern.IsMatch(form "slug" r)) -> return! back here "The address takes lowercase letters, digits and dashes." ctx
    | Some price ->
      try
        do! updateProduct id (form "slug" r) (form "name" r) (form "description" r) price (form "active" r = "on")
        return! back here "Saved." ctx
      with :? Suave.Hosting.DatabaseException as e when e.Message.Contains "UNIQUE" ->
        return! back here "Another product has that address." ctx }

let private deleteFromBucket (key : string) =
  match Config.bucket () with
  | Some b ->
    async {
      try
        let url = S3.presign b.endpoint b.region b.bucket b.accessKey b.secretKey "DELETE" key 300 DateTime.UtcNow
        use client = new Net.Http.HttpClient(Timeout = TimeSpan.FromSeconds 20.)
        use! _ = client.DeleteAsync url |> Async.AwaitTask
        ()
      with e -> eprintfn "deleting %s from the bucket: %s" key e.Message
    } |> Async.Start
  | None -> ()

let private removeProduct (id : int64) (_ : Settings) : WebPart =
  fun ctx -> async {
    match! productById id with
    | Some (_, _, images) ->
      for i in images do deleteFromBucket i.key
      do! deleteProduct id
      return! back "/admin/products" "Deleted." ctx
    | None -> return! Redirection.FOUND "/admin/products" ctx }

let private moveProduct (id : int64) (_ : Settings) : WebPart =
  fun ctx -> async {
    let by = match form "by" ctx.request with "-1" -> -1 | _ -> 1
    do! Data.moveProduct id by
    return! Redirection.FOUND "/admin/products" ctx }

let private productOfVariant (variant : int64) =
  Suave.Hosting.Db.query "select product from variants where id = ?" [ box variant ]
  |> Async.map (List.tryHead >> Option.map (fun r -> r.Int64 "product"))

let private addVariant (product : int64) (_ : Settings) : WebPart =
  fun ctx -> async {
    do! Data.addVariant product (form "name" ctx.request)
    return! back (sprintf "/admin/products/%d" product) "Option added." ctx }

let private saveVariant (id : int64) (s : Settings) : WebPart =
  fun ctx -> async {
    let r = ctx.request
    match! productOfVariant id with
    | None -> return! Redirection.FOUND "/admin/products" ctx
    | Some product ->
      let here = sprintf "/admin/products/%d" product
      let price = match form "price" r with "" -> Ok None | t -> (match Config.parseAmount s.currency t with Some a -> Ok (Some a) | None -> Error "The option's price should be an amount, or empty.")
      let stock = match form "stock" r with "" -> Ok None | t -> (match Int64.TryParse t with | true, n when n >= 0L -> Ok (Some n) | _ -> Error "Stock should be a whole number, or empty for unlimited.")
      match price, stock with
      | Ok price, Ok stock ->
        do! updateVariant id (form "name" r) (form "sku" r) price stock
        return! back here "Option saved." ctx
      | Error e, _ | _, Error e -> return! back here e ctx }

let private removeVariant (id : int64) (_ : Settings) : WebPart =
  fun ctx -> async {
    match! productOfVariant id with
    | None -> return! Redirection.FOUND "/admin/products" ctx
    | Some product ->
      let! deleted = deleteVariant id
      return! back (sprintf "/admin/products/%d" product) (if deleted then "Option deleted." else "A product keeps at least one option.") ctx }

let private extension (name : string) =
  let ext = IO.Path.GetExtension(name).ToLowerInvariant().TrimStart '.'
  if ext.Length > 0 && ext.Length <= 5 && ext |> Seq.forall Char.IsAsciiLetterOrDigit then "." + ext else ""

let private json (value : obj) : WebPart = Successful.OK (JsonSerializer.Serialize value) >=> Writers.setMimeType "application/json"

/// An address the browser can upload one picture to, straight to the bucket.
let private signUpload (product : int64) (_ : Settings) : WebPart =
  fun ctx ->
    match Config.bucket () with
    | None -> json {| error = "No image bucket is set up." |} ctx
    | Some b ->
      let key = sprintf "products/%d/%s%s" product (Guid.NewGuid().ToString "n") (extension (form "name" ctx.request))
      let url = S3.presign b.endpoint b.region b.bucket b.accessKey b.secretKey "PUT" key 600 DateTime.UtcNow
      json {| url = url; key = key |} ctx

let private addImage (product : int64) (_ : Settings) : WebPart =
  fun ctx -> async {
    let key = form "key" ctx.request
    if key.StartsWith(sprintf "products/%d/" product) then
      do! Data.addImage product key (form "alt" ctx.request)
      return! json {| ok = true |} ctx
    else return! RequestErrors.BAD_REQUEST "Not this product's picture." ctx }

let private productOfImage (id : int64) =
  Suave.Hosting.Db.query "select product from images where id = ?" [ box id ]
  |> Async.map (List.tryHead >> Option.map (fun r -> r.Int64 "product"))

let private removeImage (id : int64) (_ : Settings) : WebPart =
  fun ctx -> async {
    let! product = productOfImage id
    let! key = deleteImage id
    key |> Option.iter deleteFromBucket
    return! Redirection.FOUND (match product with Some p -> sprintf "/admin/products/%d" p | None -> "/admin/products") ctx }

let private makeFirst (id : int64) (_ : Settings) : WebPart =
  fun ctx -> async {
    let! product = productOfImage id
    do! firstImage id
    return! Redirection.FOUND (match product with Some p -> sprintf "/admin/products/%d" p | None -> "/admin/products") ctx }

let private settingsPage (s : Settings) : WebPart =
  fun ctx -> html (Views.settingsPage s (note "note" ctx)) ctx

let private saveSettings (s : Settings) : WebPart =
  fun ctx -> async {
    let r = ctx.request
    let currency = (form "currency" r).ToLowerInvariant()
    if currency.Length <> 3 || not (currency |> Seq.forall Char.IsAsciiLetterLower) then return! back "/admin/settings" "The currency is a three-letter code, like usd." ctx
    else
      match Config.parseAmount currency (match form "shipping" r with "" -> "0" | t -> t), (match form "free_over" r with "" -> Some None | t -> Config.parseAmount currency t |> Option.map Some) with
      | Some shipping, Some freeOver ->
        let countries =
          (form "countries" r).Split([| ','; ' ' |], StringSplitOptions.RemoveEmptyEntries)
          |> Array.map (fun c -> c.ToUpperInvariant())
          |> Array.filter (fun c -> c.Length = 2 && c |> Seq.forall Char.IsAsciiLetterUpper)
          |> String.concat ","
        do! Data.saveSettings
              [ "name", (match form "name" r with "" -> "My shop" | n -> n); "tagline", form "tagline" r; "currency", currency
                "countries", countries; "shipping", string shipping; "free_over", (freeOver |> Option.map string |> Option.defaultValue "")
                "accent", form "accent" r; "owner_email", form "owner_email" r ]
        return! back "/admin/settings" "Saved." ctx
      | _ -> return! back "/admin/settings" "Shipping amounts should be amounts, like 4.99." ctx }

let private setupPage (s : Settings) : WebPart = fun ctx -> html (Views.setup s (baseUrl ctx) true) ctx

let private signOut : WebPart = fun ctx -> (Auth.signOut (secure ctx) >=> Redirection.FOUND "/") ctx

let routes : WebPart =
  choose [
    GET >=> path "/admin/signin" >=> signInPage
    POST >=> path "/admin/signin" >=> signIn
    POST >=> path "/admin/signout" >=> signOut
    GET >=> path "/admin" >=> signedIn ordersPage
    GET >=> pathScan "/admin/orders/%d" (fun id -> signedIn (orderPage id))
    POST >=> pathScan "/admin/orders/%d/shipped" (fun id -> signedIn (shipped id))
    GET >=> path "/admin/products" >=> signedIn productsPage
    POST >=> path "/admin/products" >=> signedIn createProduct
    GET >=> pathScan "/admin/products/%d" (fun id -> signedIn (productPage id))
    POST >=> pathScan "/admin/products/%d/delete" (fun id -> signedIn (removeProduct id))
    POST >=> pathScan "/admin/products/%d/move" (fun id -> signedIn (moveProduct id))
    POST >=> pathScan "/admin/products/%d/variants" (fun id -> signedIn (addVariant id))
    POST >=> pathScan "/admin/products/%d/images/sign" (fun id -> signedIn (signUpload id))
    POST >=> pathScan "/admin/products/%d/images" (fun id -> signedIn (addImage id))
    POST >=> pathScan "/admin/products/%d" (fun id -> signedIn (saveProduct id))
    POST >=> pathScan "/admin/variants/%d/delete" (fun id -> signedIn (removeVariant id))
    POST >=> pathScan "/admin/variants/%d" (fun id -> signedIn (saveVariant id))
    POST >=> pathScan "/admin/images/%d/delete" (fun id -> signedIn (removeImage id))
    POST >=> pathScan "/admin/images/%d/first" (fun id -> signedIn (makeFirst id))
    GET >=> path "/admin/settings" >=> signedIn settingsPage
    POST >=> path "/admin/settings" >=> signedIn saveSettings
    GET >=> path "/admin/setup" >=> fun ctx -> async {
      let! s = settings ()
      if Auth.isSignedIn ctx then return! setupPage s ctx
      else return! html (Views.setup s (baseUrl ctx) false) ctx }
  ]