/// A shop for Suave apps: products and their pictures, a cart, payment on
/// Stripe's own page, and an admin at /admin. See the README to set it up.
module App

open Suave
open Suave.Filters
open Suave.Operators

// When the app starts: the database's schema, brought up to date.
Shop.Data.migrate ()

let app : WebPart =
  choose [
    Shop.Store.routes
    Shop.Admin.routes
    GET >=> path "/robots.txt" >=> Successful.OK "User-agent: *\nDisallow: /admin\nDisallow: /cart\nDisallow: /checkout\n"
    RequestErrors.NOT_FOUND "Not found."
  ]
