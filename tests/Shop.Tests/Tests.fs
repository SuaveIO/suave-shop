module Shop.Tests

open System
open Expecto
open Shop

let private session (extra : string) =
  sprintf """{"id":"evt_1","type":"checkout.session.completed","data":{"object":{"id":"cs_test_1","client_reference_id":"42","amount_total":2350,
  "currency":"usd","payment_intent":"pi_1","customer_details":{"email":"ada@example.com","name":"Ada"}%s}}}""" extra

[<Tests>]
let s3 =
  testList "S3 presigned URLs" [
    test "AWS's published example signs to its published signature" {
      // docs.aws.amazon.com/AmazonS3/latest/API/sigv4-query-string-auth.html
      let url =
        S3.presignHost "https" "examplebucket.s3.amazonaws.com" "/test.txt" "us-east-1" "AKIAIOSFODNN7EXAMPLE"
          "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY" "GET" 86400 (DateTime(2013, 5, 24, 0, 0, 0, DateTimeKind.Utc))
      Expect.stringEnds url "X-Amz-Signature=aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404" "the signature"
      Expect.stringContains url "X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20130524%2Fus-east-1%2Fs3%2Faws4_request" "the credential scope"
    }
    test "path-style URLs keep the endpoint's port and encode the key" {
      let url = S3.presign (Uri "http://127.0.0.1:9000") "auto" "shop" "k" "s" "PUT" "products/1/a b.png" 600 DateTime.UtcNow
      Expect.stringStarts url "http://127.0.0.1:9000/shop/products/1/a%20b.png?X-Amz-Algorithm=AWS4-HMAC-SHA256" "host, port and path"
    }
    test "encoding follows RFC 3986" {
      Expect.equal (S3.encode false "a b/c~d_e-f.g+é") "a%20b%2Fc~d_e-f.g%2B%C3%A9" "a query value"
      Expect.equal (S3.encode true "a b/c") "a%20b/c" "a path keeps its slashes"
    }
  ]

[<Tests>]
let stripe =
  testList "Stripe webhooks" [
    test "a signed event is accepted; a changed one, another secret or an old one is not" {
      let now = DateTimeOffset.UtcNow
      let payload = session ""
      let header = Stripe.sign "whsec_test" payload now
      Expect.equal (Stripe.verify "whsec_test" payload header now) (Ok ()) "signed"
      Expect.isError (Stripe.verify "whsec_test" (payload + " ") header now) "changed"
      Expect.isError (Stripe.verify "whsec_other" payload header now) "another secret"
      Expect.isError (Stripe.verify "whsec_test" payload header (now + TimeSpan.FromMinutes 6.)) "too old"
      Expect.isError (Stripe.verify "whsec_test" payload "" now) "no header"
      Expect.isError (Stripe.verify "" payload header now) "no secret set"
      let rolled = sprintf "%s,v1=%s" header (String('0', 64))
      Expect.equal (Stripe.verify "whsec_test" payload rolled now) (Ok ()) "one of several signatures matching is enough"
    }
    test "a completed session's order, customer and address are read, from either place Stripe puts the address" {
      let address = """{"name":"Ada","address":{"line1":"1 Main St","city":"Springfield","postal_code":"62701","country":"US"}}"""
      for extra in [ sprintf ""","collected_information":{"shipping_details":%s}""" address; sprintf ""","shipping_details":%s""" address ] do
        match Stripe.parseEvent (session extra) with
        | Ok (Stripe.Completed s) ->
          Expect.equal (s.id, s.orderId, s.email, s.amountTotal, s.paymentIntent) ("cs_test_1", Some 42L, "ada@example.com", 2350L, "pi_1") "the session"
          Expect.equal (s.shipping |> Option.map (fun a -> a.line1, a.city, a.country)) (Some ("1 Main St", "Springfield", "US")) "the address"
        | other -> failtestf "%A" other
    }
    test "expired sessions and other events are told apart, and junk is refused" {
      match Stripe.parseEvent ((session "").Replace("completed", "expired")) with
      | Ok (Stripe.Expired s) -> Expect.equal s.orderId (Some 42L) "expired"
      | other -> failtestf "%A" other
      Expect.equal (Stripe.parseEvent """{"type":"charge.refunded","data":{"object":{}}}""") (Ok (Stripe.Other "charge.refunded")) "other"
      Expect.isError (Stripe.parseEvent "not json") "junk"
    }
  ]

[<Tests>]
let cart =
  testList "the cart cookie" [
    test "lines are read, merged and capped; what cannot be read is left out" {
      Expect.equal (Cart.parse "3:1.4:2") [ { variant = 3L; quantity = 1 }; { variant = 4L; quantity = 2 } ] "two lines"
      Expect.equal (Cart.parse "3:1.x:2.5:-1.6.7:1:1.3:2") [ { variant = 3L; quantity = 3 } ] "junk skipped, the same variant merged"
      Expect.equal (Cart.parse "9:500") [ { variant = 9L; quantity = Cart.maxQuantity } ] "quantities capped"
      Expect.equal (Cart.parse (String.concat "." [ for i in 1 .. 50 -> sprintf "%d:1" i ])).Length Cart.maxLines "lines capped"
      Expect.equal (Cart.parse null) [] "no cookie"
    }
    test "adding, setting and removing" {
      let lines = [] |> Cart.add 3L 1 |> Cart.add 4L 2 |> Cart.add 3L 1
      Expect.equal (Cart.render lines) "3:2.4:2" "added"
      Expect.equal (Cart.render (Cart.set 4L 5 lines)) "3:2.4:5" "set"
      Expect.equal (Cart.render (Cart.set 3L 0 lines)) "4:2" "removed"
      Expect.equal (Cart.count lines) 4 "counted"
    }
  ]

[<Tests>]
let money =
  testList "money" [
    test "amounts are read and shown in the currency's smallest unit" {
      Expect.equal (Config.parseAmount "usd" "19.99") (Some 1999L) "dollars"
      Expect.equal (Config.parseAmount "usd" "1,250") (Some 125000L) "thousands"
      Expect.equal (Config.parseAmount "jpy" "1500") (Some 1500L) "yen have no cents"
      Expect.equal (Config.parseAmount "usd" "abc") None "not an amount"
      Expect.equal (Config.parseAmount "usd" "-1") None "not negative"
      Expect.equal (Config.money "usd" 1999L) "$19.99" "shown"
      Expect.equal (Config.money "jpy" 1500L) "¥1500" "yen"
      Expect.equal (Config.money "sek" 9900L) "99.00 SEK" "by code"
    }
  ]

[<EntryPoint>]
let main argv = runTestsInAssemblyWithCLIArgs [] argv
