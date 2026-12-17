/// Presigned URLs for an S3-compatible bucket (AWS Signature Version 4, query
/// signing): the browser uploads straight to the bucket with one, and the
/// shop deletes with another. Path-style addresses (endpoint/bucket/key), which
/// R2, B2, OVH, MinIO and AWS all accept.
module Shop.S3

open System
open System.Security.Cryptography
open System.Text

let private hex (bytes : byte[]) = Convert.ToHexString(bytes).ToLowerInvariant()
let private sha256 (text : string) = hex (SHA256.HashData(Encoding.UTF8.GetBytes text))
let private hmac (key : byte[]) (text : string) = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes text)

/// RFC 3986 encoding, as SigV4 wants it: unreserved characters stay, the rest
/// is %XX in upper case; '/' stays in paths when `path` is true.
let encode (path : bool) (text : string) =
  let sb = StringBuilder()
  for b in Encoding.UTF8.GetBytes text do
    let c = char b
    if (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c = '-' || c = '_' || c = '.' || c = '~' || (path && c = '/') then
      sb.Append c |> ignore
    else sb.AppendFormat("%{0:X2}", b) |> ignore
  sb.ToString()

/// A presigned URL for `method'` on `https://host/path`, valid `expires`
/// seconds from `now`. `host` includes a port when it is not the default.
let presignHost (scheme : string) (host : string) (path : string) (region : string) (accessKey : string) (secretKey : string)
                (method' : string) (expires : int) (now : DateTime) =
  let date = now.ToUniversalTime().ToString("yyyyMMdd")
  let stamp = now.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'")
  let scope = sprintf "%s/%s/s3/aws4_request" date region
  let query =
    [ "X-Amz-Algorithm", "AWS4-HMAC-SHA256"
      "X-Amz-Credential", accessKey + "/" + scope
      "X-Amz-Date", stamp
      "X-Amz-Expires", string expires
      "X-Amz-SignedHeaders", "host" ]
    |> List.sortBy fst
    |> List.map (fun (k, v) -> encode false k + "=" + encode false v)
    |> String.concat "&"
  let canonicalPath = encode true path
  let canonical = String.concat "\n" [ method'; canonicalPath; query; "host:" + host; ""; "host"; "UNSIGNED-PAYLOAD" ]
  let toSign = String.concat "\n" [ "AWS4-HMAC-SHA256"; stamp; scope; sha256 canonical ]
  let key =
    [ region; "s3"; "aws4_request" ]
    |> List.fold hmac (hmac (Encoding.UTF8.GetBytes("AWS4" + secretKey)) date)
  let signature = hex (hmac key toSign)
  sprintf "%s://%s%s?%s&X-Amz-Signature=%s" scheme host canonicalPath query signature

/// A presigned URL for an object of the bucket, path-style.
let presign (endpoint : Uri) (region : string) (bucket : string) (accessKey : string) (secretKey : string)
            (method' : string) (key : string) (expires : int) (now : DateTime) =
  let host = if endpoint.IsDefaultPort then endpoint.Host else sprintf "%s:%d" endpoint.Host endpoint.Port
  let basePath = endpoint.AbsolutePath.TrimEnd '/'
  presignHost endpoint.Scheme host (sprintf "%s/%s/%s" basePath bucket (key.TrimStart '/')) region accessKey secretKey method' expires now