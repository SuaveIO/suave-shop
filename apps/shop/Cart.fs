/// The cart, kept in a cookie: variant ids and quantities only. Names and
/// prices always come from the database, so a changed cookie changes nothing
/// but what is in the cart.
module Shop.Cart

open System

let cookieName = "cart"
let maxLines = 30
let maxQuantity = 99

type Line = { variant : int64; quantity : int }

/// "12:1.13:2" (the cookie's value) as lines; what cannot be read is left out.
let parse (text : string) : Line list =
  if String.IsNullOrWhiteSpace text then []
  else
    text.Split('.', StringSplitOptions.RemoveEmptyEntries)
    |> Array.choose (fun part ->
      match part.Split ':' with
      | [| v; q |] ->
        match Int64.TryParse v, Int32.TryParse q with
        | (true, v), (true, q) when v > 0L && q > 0 -> Some (v, q)
        | _ -> None
      | _ -> None)
    |> Array.groupBy fst
    |> Array.map (fun (v, qs) -> { variant = v; quantity = min maxQuantity (qs |> Array.sumBy snd) })
    |> Array.truncate maxLines
    |> List.ofArray

let render (lines : Line list) =
  lines |> List.map (fun l -> sprintf "%d:%d" l.variant l.quantity) |> String.concat "."

/// Adds `quantity` of a variant.
let add (variant : int64) (quantity : int) (lines : Line list) =
  parse (render (lines @ [ { variant = variant; quantity = quantity } ]))

/// Sets a variant's quantity; 0 removes it.
let set (variant : int64) (quantity : int) (lines : Line list) =
  let others = lines |> List.filter (fun l -> l.variant <> variant)
  if quantity <= 0 then others
  else
    let index = lines |> List.tryFindIndex (fun l -> l.variant = variant)
    let line = { variant = variant; quantity = min maxQuantity quantity }
    match index with
    | Some i -> lines |> List.mapi (fun j l -> if j = i then line else l)
    | None -> others @ [ line ]

let count (lines : Line list) = lines |> List.sumBy (fun l -> l.quantity)