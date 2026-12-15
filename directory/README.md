# rFactor 1 VR Internet directory

The launcher uses `GET /v1/rooms` to refresh the protected list on demand. A host
opts in separately for each run. The host opens the lobby before starting the server.
After preparing any shared files, the launcher advertises a waiting event
with a ready count. Once both game ports are
bound, the launcher advertises the same event as joinable. It sends a signed
`PUT` once a minute, sooner on start or count changes (at most once per ten
seconds for counts), and a `DELETE` when hosting ends.
Clients never send their game password to the directory. The launcher's random
per-room key authorizes changes to one address and port. The Worker
stores only a SHA-256 digest and uses the Cloudflare-provided source IPv4 address.

This is a directory of self-reported game rooms. A listing is no guarantee of
reachability, content integrity, user identity or occupied seats. Requests do
not initiate connections from the Worker to the hosts. Only joining a room
initiates the game connection. There is no account, player database or relay.

The host launcher queries its own game's loopback status port. Only the optional
human driver count (`Connected`) is added to its listing. The Worker derives
`Region` (US or continent code) and `EdgePing` (host-to-Cloudflare round trip
in milliseconds) from the host's request metadata. Both are optional. The
Worker ignores client-provided location and ping. It stores no city or coordinates.

## Who can read the list

Ordinary browser requests receive HTTP 401. On first Internet use the launcher
creates a non-exportable ECDSA P-256 key in the Windows software key store,
scoped to the current user and installation directory. The private key stays
on the PC. A signed `POST /v1/session` registers the public key and returns a
random 15-minute token. The launcher keeps the token in memory and renews it
automatically. The Worker stores the token hash and public key until cleanup.

The Worker verifies each signature over the method, path, key, token, sequence,
optional host key and request body. D1 atomically advances a per-token sequence
for every accepted request. Signatures from another key, expired sessions and
replayed operations fail. To block a known key, insert its canonical public key
from `directory_sessions` into `revoked_keys(public_key)`. This also blocks
renewal. Never log tokens, signatures, host keys or personal addresses.

Browsing returns room details and an opaque ID. Only a separate signed
`GET /v1/rooms/{id}` returns the current address and port, subject to tighter
limits. This game lookup rejects waiting lobbies. A separate signed
`GET /v1/rooms/{id}/lobby` uses the same limits and resolves only waiting
hosts advertising a TLS certificate fingerprint. The launcher asks for the
endpoint on Join lobby, Join or after the driver confirms a download.
Names, messages, ready signals and remote query reports go directly to the host
on the pinned TLS socket, one TCP port above the game port. The Worker receives
only counts. It has no chat storage, outbound probe or relay. If the driver and host share
a public IPv4 address, the response also includes the host's LAN discovery ID.
The list omits the address, port and LAN ID. For shared events the list includes
the ZIP size, SHA-256 and TLS certificate fingerprint. Content goes directly
from the host launcher to the driver. Both engines use the same validated class
list and optional download metadata. The game and host launcher handle passwords.

Enrollment is automatic. This proves possession of a registered key. It cannot
prove that a caller runs an unmodified launcher or prevent a custom client from
registering another key. Never rely on an embedded shared secret
([RFC 8252, section 8.5](https://www.rfc-editor.org/rfc/rfc8252.html#section-8.5)).
For a private session, leave listing off and share the endpoint directly.

## Local development

Run these commands from this directory using Node 24.

```powershell
npm.cmd ci
npm.cmd test
```

The tests run SQL against an in-memory SQLite database. No public registration is
necessary. For Wrangler builds, create an ignored `wrangler.local.jsonc` from the
template with the deployment's own D1 database ID in place of
`REPLACE_WITH_D1_ID`. Apply the idempotent `schema.sql` before updating the Worker,
including on databases created for the original directory. Existing rooms are
preserved. Use the rate-limit bindings from the template. Validate the bundle
before deploying changes.

```powershell
npx.cmd wrangler deploy --config wrangler.local.jsonc --dry-run
```

Deploy the directory independently of the launcher. Keep its credentials,
account configuration, dependencies and build output out of the game package.
If you deploy a separate instance, change `InternetRooms.Endpoint` in the
launcher to that instance's HTTPS URL.

## Anonymous daily statistics

Open [D1 SQL database](https://dash.cloudflare.com/?to=/:account/workers/d1) in
Cloudflare, choose **rfactor1vr-directory**, then **Console**. Paste one query
at a time and select **Execute**.

Daily activity by launcher version, newest first

```sql
SELECT day, version, list_refreshes, servers_hosted
FROM daily_stats
ORDER BY day DESC, list_refreshes DESC, version;
```

Totals for today and the previous six UTC days

```sql
SELECT version, SUM(list_refreshes) AS refreshes, SUM(servers_hosted) AS hosted
FROM daily_stats
WHERE day >= date('now', '-6 days')
GROUP BY version
ORDER BY refreshes DESC, version;
```

Only authenticated, successful server list reads and newly joinable listings
count. A server counts once when it opens, including from a waiting lobby.
Heartbeats, driver count updates and address lookups add nothing. Reopening
after removal or expiry starts a new listing. Repeated refreshes count each time.
These are activity counts. They cannot tell you how many people played.

Versions are self-reported. Missing or unrecognized headers, including those
from published builds through 0.1.30, appear as `unknown`. Only the four
columns above are recorded for statistics. There is no public statistics route.
The cleanup job keeps 90 UTC dates including today. A day without activity
has no row. Counts are best effort so a failed statistics write cannot prevent
browsing or hosting.

## Limits

The Worker returns up to 128 current listings. It allows up to four active
ports per public address and applies a 30-request per minute rate limit per
address at the edge. Registration and address lookups have separate limits of
eight and six per minute respectively, applied per address and per key.
Expired rooms disappear from reads after 180 seconds. The cleanup job runs
every five minutes. A continuously running server with stable occupancy makes
about 1,440 heartbeats a day. Budget for extra updates as players join and leave,
both the sequence update and the room update per heartbeat,
plus sessions, cleanup, browsing and joins. A live listing update also reads
the current lease by primary key. Each list refresh or new server adds one
counter write. Check D1 usage before expanding.
The launcher preserves LAN and direct IP connections during outages.
