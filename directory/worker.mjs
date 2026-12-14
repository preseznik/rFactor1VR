// Opt-in IPv4 directory. The caller cannot supply a destination address.
// All game traffic and password checks remain between the game and its clients.
import {authorize, digest, limited, reply} from "./auth.mjs";
const leaseSeconds = 180;
const number = (v, min, max) => Number.isInteger(v) && v >= min && v <= max;
const text = v => typeof v === "string" && v.length <= 96 && v.trim() && !/[\p{C}<>]/u.test(v);

function advert(r) {
  if (!r || typeof r !== "object") return null;
  const { Id, Engine, Name, Port, Series, Track, Weekend, Seats, Connected, Locked, Mode, Weather } = r;
  if (typeof Id !== "string" || !/^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/.test(Id) ||
      typeof Engine !== "string" || !/^(?:D3D9\/1\.255|Vulkan\/[0-9]{1,3}\/[a-f0-9]{64})$/.test(Engine) ||
      typeof Name !== "string" || !/^[a-z0-9][a-z0-9 ._()-]{0,25}$/i.test(Name) ||
      !number(Port,1125,65526) || !number(Seats,2,Engine.startsWith("D3D9") ? 32 : 104) ||
      (Connected != null && !number(Connected,0,Seats)) ||
      ![Series, Track, Weekend].every(text) || [Series, Track].some(v => /[\\/:]/.test(v)) ||
      typeof Locked !== "boolean" || typeof r.Started !== "boolean" || !number(Weather,0,4) ||
      (!r.Started && (Connected != null || !number(r.Ready,1,Seats))) ||
      !["Weekend","Track day","Co-op"].includes(Mode)) return null;
  const room = { Id, Engine, Name, Port, Series, Track, Weekend, Seats, Connected, Locked, Mode, Weather, Started:r.Started };
  if (!r.Started) room.Ready = r.Ready;
  if (r.LobbyCertificate != null) {
    if (typeof r.LobbyCertificate !== "string" || !/^[A-F0-9]{64}$/.test(r.LobbyCertificate)) return null;
    room.LobbyCertificate = r.LobbyCertificate;
  }
  if (r.CarFilter != null) {
    if (typeof r.CarFilter !== "string" || r.CarFilter.length > 120 ||
        !/^(?:\|[a-zA-Z0-9_.-]{1,48})+$/.test(r.CarFilter)) return null;
    room.CarFilter = r.CarFilter;
  }
  if (r.Offer != null) {
    const {Bytes,Sha256,Certificate} = r.Offer;
    const hash = h => typeof h === "string" && /^[A-F0-9]{64}$/.test(h);
    if (!room.CarFilter || !room.Started || !number(Bytes,1,2147483648) || !hash(Sha256) || !hash(Certificate)) return null;
    room.Offer = {Bytes,Sha256,Certificate};
  }
  return room;
}

// Only retain the numeric release, never the raw header or an installation identifier.
async function countActivity(db, request, now) {
  const version = /^rFactor1VR\/(\d{1,3}\.\d{1,3}\.\d{1,3})$/.exec(request.headers.get("User-Agent"))?.[1] ?? "unknown";
  const hosted = request.method === "PUT" ? 1 : 0;
  try {
    await db.prepare(
      "INSERT INTO daily_stats(day,version,list_refreshes,servers_hosted) VALUES(date(?,'unixepoch'),?,?,?) " +
      "ON CONFLICT(day,version) DO UPDATE SET list_refreshes=list_refreshes+excluded.list_refreshes, " +
      "servers_hosted=servers_hosted+excluded.servers_hosted")
      .bind(now,version,1-hosted,hosted).run();
  } catch {
    // Statistics are best effort. A failed counter must never interrupt multiplayer.
    console.warn("Directory statistics update failed");
  }
}

export default {
  async fetch(request, env, ctx) {
    const { pathname, search, protocol } = new URL(request.url);
    const method = request.method;
    const join = pathname.match(/^\/v1\/rooms\/([0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12})(\/lobby)?$/);
    if (protocol !== "https:" || search || !(join ? method === "GET" :
        pathname === "/v1/session" ? method === "POST" :
        pathname === "/v1/rooms" && ["GET","PUT","DELETE"].includes(method)))
      return reply(404, {error:"Unknown route"});
    const ip = request.headers.get("CF-Connecting-IP");
    if (!ip || !(await env.LIMIT.limit({key:ip})).success) return limited();
    const now = Math.floor(Date.now()/1000);
    const updating = method === "PUT" || method === "DELETE";
    if (updating && !number(Number(request.headers.get("Content-Length")),1,2048)) return reply(413, {error:"Invalid size"});
    const body = updating ? await request.text() : "";
    const result = await authorize(request,env,ip,pathname,body,now);
    if (result) return result;
    if (join) {
      // The same join limits apply. Only hosts offering a pinned chat socket
      // can be resolved before launch. The Worker never opens a connection.
      const condition = join[2] ? "json_extract(advert,'$.Started')=0 AND json_extract(advert,'$.LobbyCertificate') IS NOT NULL" :
        "json_extract(advert,'$.Started')=1";
      const row = await env.DB.prepare(
        "SELECT ip,port,json_extract(advert,'$.LanId') AS lanId FROM rooms " +
        "WHERE json_extract(advert,'$.Id')=? AND expires>? AND " + condition)
        .bind(join[1],now).first();
      if (!row) return reply(404,{error:"Server unavailable"});
      const target = {Address:row.ip,Port:row.port};
      // Only a joining client behind the same public IP can match this host's LAN beacon.
      if (row.ip === ip && row.lanId) target.LanId = row.lanId;
      return reply(200,target);
    }
    if (method === "GET") {
      const {results} = await env.DB.prepare(
        "SELECT json_remove(advert,'$.Port','$.LanId') AS summary FROM rooms WHERE expires > ? ORDER BY expires DESC LIMIT 128").bind(now).all();
      const response = reply(200, results.map(row => JSON.parse(row.summary)));
      ctx.waitUntil(countActivity(env.DB,request,now));
      return response;
    }
    // Cloudflare sets this header at ingress. Never accept a forwarded address in JSON.
    if (!/^\d{1,3}(?:\.\d{1,3}){3}$/.test(ip) || /^(?:0|10|127|169\.254|172\.(?:1[6-9]|2\d|3[01])|192\.168|100\.(?:6[4-9]|[7-9]\d|1[01]\d|12[0-7])|2(?:2[4-9]|[3-5]\d))\./.test(ip))
      return reply(400, {error:"Public IPv4 required"});
    const key = request.headers.get("X-Room-Key");
    if (!/^[0-9a-f]{64}$/.test(key ?? "")) return reply(400, {error:"Missing room key"});
    const hash = await digest("Bearer " + key);
    let input;
    try { input = JSON.parse(body); } catch { return reply(400, {error:"Invalid JSON"}); }
    if (method === "DELETE") {
      if (!number(input?.Port,1125,65526)) return reply(400, {error:"Invalid port"});
      await env.DB.prepare("DELETE FROM rooms WHERE ip=? AND port=? AND owner=?").bind(ip,input.Port,hash).run();
      return reply(200,{removed:true});
    }
    const room = advert(input);
    if (!room) return reply(400,{error:"Invalid listing"});
    // Sample the host's connection only. Never copy client-supplied location or
    // latency, or store precise geolocation from the edge.
    const cf = request.cf;
    if (cf?.country === "US") room.Region = "US";
    else if (["EU","NA","SA","AS","AF","OC","AN"].includes(cf?.continent)) room.Region = cf.continent;
    const rtt = cf?.clientTcpRtt || cf?.clientQuicRtt;
    if (Number.isFinite(rtt) && rtt > 0 && rtt <= 9999) room.EdgePing = Math.max(1,Math.round(rtt));
    // Namespace the handle by the private lease. A host cannot copy another
    // room's visible ID and redirect its join requests to a different endpoint.
    const id = await digest([hash,ip,room.Port,room.Id].join("/"));
    room.LanId = room.Id;
    room.Id = [id.slice(0,8),id.slice(8,12),id.slice(12,16),id.slice(16,20),id.slice(20,32)].join("-");
    // A second host can't take over a live lease.
    const upsert = env.DB.prepare("INSERT INTO rooms(ip,port,owner,advert,expires) SELECT ?,?,?,?,? WHERE " +
      "(SELECT COUNT(*) FROM rooms WHERE ip=? AND port<>? AND expires>?) < 4 " +
      "ON CONFLICT(ip,port) DO UPDATE SET owner=excluded.owner,advert=excluded.advert,expires=excluded.expires " +
      "WHERE rooms.owner=excluded.owner OR rooms.expires<=?")
      .bind(ip,room.Port,hash,JSON.stringify(room),now+leaseSeconds,ip,room.Port,now,now);
    let write;
    if (room.Started) {
      // Check the previous lease and publish in one transaction. Concurrent heartbeats
      // must not both see a new server, including when a waiting lobby opens.
      const active = env.DB.prepare(
        "SELECT 1 FROM rooms WHERE ip=? AND port=? AND expires>? AND json_extract(advert,'$.Started')=1")
        .bind(ip,room.Port,now);
      const [previous, saved] = await env.DB.batch([active,upsert]);
      write = saved;
      if (write.meta.changes && !previous.results.length) ctx.waitUntil(countActivity(env.DB,request,now));
    } else {
      write = await upsert.run();
    }
    return write.meta.changes ? reply(200,{leaseSeconds}) : reply(409,{error:"Endpoint already listed or host limit reached"});
  },
  async scheduled(_event, env) {
    const now = Math.floor(Date.now()/1000);
    await env.DB.prepare("DELETE FROM rooms WHERE expires <= ?").bind(now).run();
    await env.DB.prepare("DELETE FROM directory_sessions WHERE expires <= ?").bind(now).run();
    // Keep today and the preceding 89 UTC dates.
    await env.DB.prepare("DELETE FROM daily_stats WHERE day < date(?,'unixepoch','-89 days')").bind(now).run();
  }
};
