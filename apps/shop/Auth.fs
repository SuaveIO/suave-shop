/// The admin's sign-in: one password (the ADMIN_PASSWORD secret), and a
/// signed session cookie. Changing the password signs every session out.
module Shop.Auth

open System
open System.Collections.Concurrent
open System.Security.Cryptography
open System.Text
open Suave
open Suave.Cookie

let cookieName = "shop_admin"
let sessionLength = TimeSpan.FromDays 7.

let private password () = defaultArg (Config.get "ADMIN_PASSWORD") ""

/// The key sessions are signed with, from the password.
let private key () = SHA256.HashData(Encoding.UTF8.GetBytes("suave-shop admin session|" + password ()))

let private mac (text : string) = Convert.ToHexString(HMACSHA256.HashData(key (), Encoding.UTF8.GetBytes text)).ToLowerInvariant()

/// A session cookie's value, valid until `expires`.
let session (expires : DateTimeOffset) =
  let t = string (expires.ToUnixTimeSeconds())
  t + "." + mac t

let validSession (value : string) (now : DateTimeOffset) =
  password () <> ""
  && (match value.Split '.' with
      | [| t; m |] ->
        match Int64.TryParse t with
        | true, expires ->
          CryptographicOperations.FixedTimeEquals(ReadOnlySpan(Encoding.ASCII.GetBytes m), ReadOnlySpan(Encoding.ASCII.GetBytes(mac t)))
          && DateTimeOffset.FromUnixTimeSeconds expires > now
        | _ -> false
      | _ -> false)

let checkPassword (given : string) =
  let expected = password ()
  expected <> ""
  && CryptographicOperations.FixedTimeEquals(ReadOnlySpan(SHA256.HashData(Encoding.UTF8.GetBytes given)), ReadOnlySpan(SHA256.HashData(Encoding.UTF8.GetBytes expected)))

// Failed sign-ins: five in fifteen minutes from one address, and it waits.
let private failures = ConcurrentDictionary<string, DateTimeOffset list>()
let private window = TimeSpan.FromMinutes 15.

let private recent (client : string) (now : DateTimeOffset) =
  match failures.TryGetValue client with
  | true, times -> times |> List.filter (fun t -> now - t < window)
  | _ -> []

let throttled (client : string) (now : DateTimeOffset) = (recent client now).Length >= 5
let failed (client : string) (now : DateTimeOffset) = failures.[client] <- now :: recent client now
let succeeded (client : string) = failures.TryRemove client |> ignore

/// The visitor's address: the platform puts it first in X-Forwarded-For.
let client (ctx : HttpContext) =
  match ctx.request.header "x-forwarded-for" with
  | Choice1Of2 v -> v.Split(',').[0].Trim()
  | _ -> string ctx.clientIpTrustProxy

let isSignedIn (ctx : HttpContext) =
  match ctx.request.cookies.TryFind cookieName with
  | Some c -> validSession c.value DateTimeOffset.UtcNow
  | None -> false

let private cookie (value : string) (expires : DateTimeOffset option) (secure : bool) =
  { HttpCookie.createKV cookieName value with
      path = Some "/admin"; httpOnly = true; secure = secure; sameSite = Some Strict; expires = expires }

let signIn (secure : bool) : WebPart =
  let expires = DateTimeOffset.UtcNow + sessionLength
  setCookie (cookie (session expires) (Some expires) secure)

let signOut (secure : bool) : WebPart =
  setCookie (cookie "" (Some (DateTimeOffset.UnixEpoch)) secure)