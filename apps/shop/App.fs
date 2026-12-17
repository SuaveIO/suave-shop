/// A shop for Suave apps: products and their pictures, a cart, payment on
/// Stripe's own page, and an admin at /admin. See the README to set it up.
module App

open Suave
open Suave.Filters
open Suave.Operators

// When the app starts: the database's schema brought up to date, and the templates.
Shop.Data.migrate ()
Shop.Views.setup ()

let private routes =
  choose [
    Shop.Store.routes
    Shop.Admin.routes
    // The stylesheet and the admin's upload script, beside the app.
    GET >=> pathScan "/assets/%s" (fun name ->
      match name with
      | "shop.css" | "upload.js" ->
        Files.file (System.IO.Path.Combine(Shop.Views.folder, "assets", name)) >=> Writers.setHeader "Cache-Control" "public, max-age=300"
      | _ -> RequestErrors.NOT_FOUND "Not found.")
    GET >=> path "/robots.txt" >=> Successful.OK "User-agent: *\nDisallow: /admin\nDisallow: /cart\nDisallow: /checkout\n"
    RequestErrors.NOT_FOUND "Not found."
  ]

let app : WebPart =
  choose [
    // What goes wrong is written to the app's log, and the visitor gets a plain page.
    fun ctx -> async {
      try return! routes ctx
      with e ->
        eprintfn "%s %s failed: %O" (ctx.request.``method``.ToString()) ctx.request.path e
        return! ServerErrors.INTERNAL_ERROR "Something went wrong. Please try again in a moment." ctx }
  ]
