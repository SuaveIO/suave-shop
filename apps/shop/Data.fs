/// The shop's data, in the app's SQL database (Suave.Hosting's Db).
module Shop.Data

open System
open Suave.Hosting

/// Brings the schema up to date: each step runs once, in order. Only add
/// steps at the end. App calls it when the app starts.
let migrate () =
  Db.migrate [
    "create table settings (key text primary key, value text not null)"
    "create table products (
       id integer primary key, slug text not null unique, name text not null, description text not null default '',
       price integer not null, active integer not null default 1, position integer not null default 0, created text not null)"
    "create table variants (
       id integer primary key, product integer not null references products(id) on delete cascade,
       name text not null default '', sku text not null default '', price integer, stock integer, position integer not null default 0)"
    "create table images (
       id integer primary key, product integer not null references products(id) on delete cascade,
       key text not null, alt text not null default '', position integer not null default 0)"
    "create table orders (
       id integer primary key, session text unique, status text not null, email text not null default '',
       name text not null default '', address text not null default '', total integer not null default 0,
       currency text not null, payment text not null default '', created text not null, paid text, shipped text)"
    "create table order_items (
       id integer primary key, order_id integer not null references orders(id) on delete cascade, variant integer,
       product_name text not null, variant_name text not null, unit integer not null, quantity integer not null)"
    "create index variants_product on variants (product); create index images_product on images (product);
     create index orders_status on orders (status, created); create index order_items_order on order_items (order_id)" ]
  |> Async.RunSynchronously

module Async =
  let map (f : 'a -> 'b) (work : Async<'a>) = async { let! x = work in return f x }

let private now () = DateTimeOffset.UtcNow.ToString("o")

// Settings

type Settings =
  { name : string
    tagline : string
    currency : string
    /// Two-letter country codes Stripe asks a shipping address in; none: no address asked.
    countries : string list
    /// The flat shipping rate, in the smallest unit; 0: free.
    shipping : int64
    /// Orders from this subtotal ship free; None: never.
    freeOver : int64 option
    accent : string
    ownerEmail : string }

let private defaults =
  Map [ "name", "My shop"; "tagline", "Things we make, sent to your door."; "currency", "usd"; "countries", "US"
        "shipping", "0"; "free_over", ""; "accent", "#0f766e"; "owner_email", "" ]

let settings () =
  async {
    let! rows = Db.query "select key, value from settings" []
    let stored = rows |> List.map (fun r -> r.String "key", r.String "value") |> Map.ofList
    let get k = match stored.TryFind k with Some v -> v | None -> defaults.[k]
    let int64Of (text : string) = match Int64.TryParse text with | true, n -> Some n | _ -> None
    return
      { name = get "name"; tagline = get "tagline"; currency = (get "currency").ToLowerInvariant()
        countries = (get "countries").Split([| ','; ' ' |], StringSplitOptions.RemoveEmptyEntries) |> Array.map (fun c -> c.ToUpperInvariant()) |> List.ofArray
        shipping = int64Of (get "shipping") |> Option.defaultValue 0L
        freeOver = int64Of (get "free_over")
        accent = get "accent"; ownerEmail = get "owner_email" }
  }

let saveSettings (values : (string * string) list) =
  Db.batch [ for k, v in values -> "insert into settings (key, value) values (?, ?) on conflict (key) do update set value = excluded.value", [ box k; box v ] ]
  |> Async.Ignore

// Products

type Variant =
  { id : int64
    product : int64
    name : string
    sku : string
    /// Its own price, else the product's.
    price : int64 option
    /// None: unlimited.
    stock : int64 option }

type Image = { id : int64; product : int64; key : string; alt : string }

type Product =
  { id : int64
    slug : string
    name : string
    description : string
    price : int64
    active : bool
    position : int64 }

let private product (r : Row) =
  { id = r.Int64 "id"; slug = r.String "slug"; name = r.String "name"; description = r.String "description"
    price = r.Int64 "price"; active = r.Bool "active"; position = r.Int64 "position" }

let private variant (r : Row) =
  { id = r.Int64 "id"; product = r.Int64 "product"; name = r.String "name"; sku = r.String "sku"
    price = r.TryInt64 "price"; stock = r.TryInt64 "stock" }

let private image (r : Row) : Image = { id = r.Int64 "id"; product = r.Int64 "product"; key = r.String "key"; alt = r.String "alt" }

let priceOf (p : Product) (v : Variant) = defaultArg v.price p.price

/// A product as the grid shows it: its first image, lowest price, and whether any is in stock.
type Card = { product : Product; image : Image option; from : int64; inStock : bool }

let products (activeOnly : bool) =
  async {
    let! ps = Db.query (sprintf "select * from products %s order by position, id" (if activeOnly then "where active = 1" else "")) []
    let! vs = Db.query "select * from variants order by position, id" []
    let! is = Db.query "select * from images order by position, id" []
    let variants = vs |> List.map variant |> List.groupBy (fun v -> v.product) |> Map.ofList
    let images = is |> List.map image |> List.groupBy (fun i -> i.product) |> Map.ofList
    return
      ps |> List.map product |> List.map (fun p ->
        let vs = variants.TryFind p.id |> Option.defaultValue []
        { product = p
          image = images.TryFind p.id |> Option.bind List.tryHead
          from = match vs with [] -> p.price | vs -> vs |> List.map (priceOf p) |> List.min
          inStock = vs |> List.exists (fun v -> v.stock |> Option.forall (fun s -> s > 0L)) })
  }

let productBy (column : string) (value : obj) =
  async {
    let! rows = Db.query (sprintf "select * from products where %s = ?" column) [ value ]
    match rows with
    | [] -> return None
    | r :: _ ->
      let p = product r
      let! vs = Db.query "select * from variants where product = ? order by position, id" [ box p.id ]
      let! is = Db.query "select * from images where product = ? order by position, id" [ box p.id ]
      return Some (p, vs |> List.map variant, is |> List.map image)
  }

let productBySlug (slug : string) = productBy "slug" (box slug)
let productById (id : int64) = productBy "id" (box id)

/// "Blue Mug!" is "blue-mug".
let slugify (text : string) =
  let chars = text.ToLowerInvariant() |> Seq.map (fun c -> if Char.IsAsciiLetterOrDigit c then c else '-') |> Array.ofSeq
  let s = String(chars).Split('-', StringSplitOptions.RemoveEmptyEntries) |> String.concat "-"
  if s = "" then "product" else s

/// A new product with one variant; its id.
let createProduct (name : string) (price : int64) =
  Db.transaction (fun tx -> async {
    let baseSlug = slugify name
    let! taken = tx.Query "select slug from products where slug = ? or slug like ?" [ box baseSlug; box (baseSlug + "-%") ]
    let used = taken |> List.map (fun r -> r.String "slug") |> set
    let slug = Seq.initInfinite (fun i -> if i = 0 then baseSlug else sprintf "%s-%d" baseSlug (i + 1)) |> Seq.find (used.Contains >> not)
    let! position = tx.Query "select coalesce(max(position), 0) + 1 as p from products" []
    let! added =
      tx.Exec "insert into products (slug, name, price, active, position, created) values (?, ?, ?, 0, ?, ?)"
        [ box slug; box name; box price; box (position.Head.Int64 "p"); box (now ()) ]
    let! _ = tx.Exec "insert into variants (product, name) values (?, '')" [ box added.lastId ]
    return added.lastId })

let updateProduct (id : int64) (slug : string) (name : string) (description : string) (price : int64) (active : bool) =
  Db.exec "update products set slug = ?, name = ?, description = ?, price = ?, active = ? where id = ?"
    [ box slug; box name; box description; box price; box active; box id ] |> Async.Ignore

let deleteProduct (id : int64) = Db.exec "delete from products where id = ?" [ box id ] |> Async.Ignore

/// Moves a product one place up (-1) or down (+1) in the grid.
let moveProduct (id : int64) (by : int) =
  Db.transaction (fun tx -> async {
    let! rows = tx.Query "select id from products order by position, id" []
    let ids = rows |> List.map (fun r -> r.Int64 "id") |> Array.ofList
    match Array.tryFindIndex ((=) id) ids with
    | Some i when i + by >= 0 && i + by < ids.Length ->
      let j = i + by
      let a, b = ids.[i], ids.[j]
      ids.[i] <- b
      ids.[j] <- a
      for k in 0 .. ids.Length - 1 do
        let! _ = tx.Exec "update products set position = ? where id = ?" [ box (k + 1); box ids.[k] ]
        ()
    | _ -> () })

let addVariant (product : int64) (name : string) =
  Db.exec "insert into variants (product, name, position) values (?, ?, (select coalesce(max(position), 0) + 1 from variants where product = ?))"
    [ box product; box name; box product ] |> Async.Ignore

let updateVariant (id : int64) (name : string) (sku : string) (price : int64 option) (stock : int64 option) =
  Db.exec "update variants set name = ?, sku = ?, price = ?, stock = ? where id = ?" [ box name; box sku; box price; box stock; box id ] |> Async.Ignore

/// Deletes a variant, but never a product's last one.
let deleteVariant (id : int64) =
  Db.exec "delete from variants where id = ? and (select count(*) from variants v where v.product = variants.product) > 1" [ box id ]
  |> Async.map (fun o -> o.changes > 0L)

let addImage (product : int64) (key : string) (alt : string) =
  Db.exec "insert into images (product, key, alt, position) values (?, ?, ?, (select coalesce(max(position), 0) + 1 from images where product = ?))"
    [ box product; box key; box alt; box product ] |> Async.Ignore

/// Deletes an image; its bucket key, to delete there too.
let deleteImage (id : int64) =
  async {
    let! rows = Db.query "select key from images where id = ?" [ box id ]
    let! _ = Db.exec "delete from images where id = ?" [ box id ]
    return rows |> List.tryHead |> Option.map (fun r -> r.String "key")
  }

/// Makes an image the product's first.
let firstImage (id : int64) =
  Db.exec "update images set position = (select min(position) - 1 from images i where i.product = images.product) where id = ?" [ box id ] |> Async.Ignore

// The cart, priced

type Item =
  { variant : Variant
    product : Product
    image : Image option
    quantity : int
    unit : int64 }

/// The cart's lines, with what they are and cost now; lines whose variant is
/// gone or whose product is not for sale are left out.
let price (lines : Cart.Line list) =
  async {
    let! items =
      lines |> List.map (fun l -> async {
        let! rows = Db.query "select v.*, p.id as pid from variants v join products p on p.id = v.product where v.id = ? and p.active = 1" [ box l.variant ]
        match rows with
        | [] -> return None
        | r :: _ ->
          match! productById (r.Int64 "pid") with
          | Some (p, _, images) ->
            let v = variant r
            return Some { variant = v; product = p; image = List.tryHead images; quantity = l.quantity; unit = priceOf p v }
          | None -> return None })
      |> Async.Sequential
    return items |> Array.choose id |> List.ofArray
  }

let label (i : Item) = if i.variant.name = "" then i.product.name else sprintf "%s (%s)" i.product.name i.variant.name

// Orders

type Order =
  { id : int64
    session : string
    status : string
    email : string
    name : string
    address : string
    total : int64
    currency : string
    payment : string
    created : DateTimeOffset
    paid : DateTimeOffset option
    shipped : DateTimeOffset option }

type OrderItem = { productName : string; variantName : string; unit : int64; quantity : int64 }

let private order (r : Row) =
  let time (name : string) = r.TryString name |> Option.map (fun t -> DateTimeOffset.Parse(t, Globalization.CultureInfo.InvariantCulture))
  { id = r.Int64 "id"; session = defaultArg (r.TryString "session") ""; status = r.String "status"; email = r.String "email"
    name = r.String "name"; address = r.String "address"; total = r.Int64 "total"; currency = r.String "currency"
    payment = r.String "payment"; created = (time "created").Value; paid = time "paid"; shipped = time "shipped" }

/// Takes the items out of stock and records a pending order, all or nothing.
/// Error says which item does not have enough.
let reserve (items : Item list) (currency : string) =
  // The first item there is not enough of, and how many are left; None when all were taken.
  let rec take (tx : Db.Transaction) (remaining : Item list) : Async<(Item * int64) option> =
    async {
      match remaining with
      | [] -> return None
      | i :: rest ->
        let! changed =
          tx.Exec "update variants set stock = stock - ? where id = ? and stock is not null and stock >= ?"
            [ box i.quantity; box i.variant.id; box i.quantity ]
        if changed.changes > 0L then return! take tx rest
        else
          let! rows = tx.Query "select stock from variants where id = ?" [ box i.variant.id ]
          match rows with
          // Unlimited stock is not counted.
          | r :: _ when r.IsNull "stock" -> return! take tx rest
          | r :: _ -> return Some (i, r.Int64 "stock")
          | [] -> return Some (i, 0L)
    }
  let record (tx : Db.Transaction) =
    async {
      let total = items |> List.sumBy (fun i -> i.unit * int64 i.quantity)
      let! o = tx.Exec "insert into orders (status, currency, total, created) values ('pending', ?, ?, ?)" [ box currency; box total; box (now ()) ]
      for i in items do
        let! _ =
          tx.Exec "insert into order_items (order_id, variant, product_name, variant_name, unit, quantity) values (?, ?, ?, ?, ?, ?)"
            [ box o.lastId; box i.variant.id; box i.product.name; box i.variant.name; box i.unit; box i.quantity ]
        ()
      return o.lastId
    }
  async {
    try
      let! order =
        Db.transaction (fun tx -> async {
          match! take tx items with
          | Some (i, left) ->
            // The message is bound first: the F# compiler in .NET SDK 10.0.4xx emits invalid
            // code for `raise (SomeException(if ... then ... else ...))` inside an async.
            let message = if left <= 0L then sprintf "%s is sold out." (label i) else sprintf "Only %d of %s left." left (label i)
            // Throwing rolls the transaction back: nothing stays reserved.
            return raise (InvalidOperationException message)
          | None -> return! record tx })
      return Ok order
    with :? InvalidOperationException as e -> return Error e.Message
  }

let attachSession (order : int64) (session : string) =
  Db.exec "update orders set session = ? where id = ?" [ box session; box order ] |> Async.Ignore

/// Puts a pending order's items back in stock and closes it as `status`;
/// false if it was not pending (already paid, or already released).
let release (order : int64) (status : string) =
  Db.transaction (fun tx -> async {
    let! closed = tx.Exec "update orders set status = ? where id = ? and status = 'pending'" [ box status; box order ]
    if closed.changes = 0L then return false
    else
      let! _ =
        tx.Exec "update variants set stock = stock + (select sum(quantity) from order_items i where i.order_id = ? and i.variant = variants.id)
                 where stock is not null and id in (select variant from order_items where order_id = ?)" [ box order; box order ]
      return true })

/// Releases pending orders older than `age`: their Checkout sessions have expired.
let releaseStale (age : TimeSpan) =
  async {
    let cutoff = DateTimeOffset.UtcNow - age
    let! rows = Db.query "select id, created from orders where status = 'pending'" []
    for r in rows do
      if DateTimeOffset.Parse(r.String "created", Globalization.CultureInfo.InvariantCulture) < cutoff then
        let! _ = release (r.Int64 "id") "expired"
        ()
  }

let private addressText (a : Stripe.Address) =
  [ a.name; a.line1; a.line2; String.Join(" ", [ a.postalCode; a.city ] |> List.filter ((<>) "")); a.state; a.country ]
  |> List.filter (String.IsNullOrWhiteSpace >> not)
  |> String.concat "\n"

/// Records a completed payment; the order, if it was not already paid.
let markPaid (s : Stripe.Session) =
  Db.transaction (fun tx -> async {
    let! rows = tx.Query "select * from orders where session = ? or (id = ? and session is null)" [ box s.id; box (defaultArg s.orderId -1L) ]
    match rows |> List.map order with
    | o :: _ when o.status = "pending" || o.status = "expired" ->
      if o.status = "expired" then
        // Paid after the shop let its stock go: take it again (it may go below zero; the admin sees it).
        let! _ =
          tx.Exec "update variants set stock = stock - (select sum(quantity) from order_items i where i.order_id = ? and i.variant = variants.id)
                   where stock is not null and id in (select variant from order_items where order_id = ?)" [ box o.id; box o.id ]
        ()
      let! _ =
        tx.Exec "update orders set status = 'paid', session = ?, email = ?, name = ?, address = ?, total = ?, currency = ?, payment = ?, paid = ? where id = ?"
          [ box s.id; box s.email; box s.customerName; box (s.shipping |> Option.map addressText |> Option.defaultValue "")
            box (if s.amountTotal > 0L then s.amountTotal else o.total); box (if s.currency <> "" then s.currency else o.currency)
            box s.paymentIntent; box (now ()); box o.id ]
      let! fresh = tx.Query "select * from orders where id = ?" [ box o.id ]
      return Some (order fresh.Head)
    | _ -> return None })

/// A Checkout session that expired unpaid: its stock comes back.
let markExpired (s : Stripe.Session) =
  async {
    let! rows = Db.query "select id from orders where session = ? or (id = ? and session is null)" [ box s.id; box (defaultArg s.orderId -1L) ]
    match rows with
    | r :: _ -> return! release (r.Int64 "id") "expired"
    | [] -> return false
  }

let orders (status : string option) =
  async {
    let! rows =
      match status with
      | Some s -> Db.query "select * from orders where status = ? order by id desc limit 200" [ box s ]
      | None -> Db.query "select * from orders where status <> 'pending' and status <> 'expired' order by id desc limit 200" []
    return rows |> List.map order
  }

let orderBySession (session : string) =
  Db.query "select * from orders where session = ?" [ box session ] |> Async.map (List.tryHead >> Option.map order)

let orderById (id : int64) =
  async {
    let! rows = Db.query "select * from orders where id = ?" [ box id ]
    match rows with
    | [] -> return None
    | r :: _ ->
      let! items = Db.query "select * from order_items where order_id = ? order by id" [ box id ]
      return Some (order r, items |> List.map (fun i -> { productName = i.String "product_name"; variantName = i.String "variant_name"; unit = i.Int64 "unit"; quantity = i.Int64 "quantity" }))
  }

let markShipped (id : int64) =
  Db.exec "update orders set status = 'shipped', shipped = ? where id = ? and status = 'paid'" [ box (now ()); box id ] |> Async.Ignore

/// Counts for the admin's tabs.
let orderCounts () =
  async {
    let! rows = Db.query "select status, count(*) as n from orders group by status" []
    return rows |> List.map (fun r -> r.String "status", r.Int64 "n") |> Map.ofList
  }