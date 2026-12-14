import { test } from "node:test";
import assert from "node:assert/strict";
import { DatabaseSync } from "node:sqlite";
import { readFileSync } from "node:fs";
import worker from "./worker.mjs";

const room = { Id:"149cc285-5b3e-4e88-9c88-c800c63d45cb", Engine:"D3D9/1.255", Name:"Saturday",
  Port:34397, Series:"SRGP", Track:"MILLS_LONG", Weekend:"5 laps", Seats:8, Locked:true,
  Mode:"Weekend", Weather:1, Started:true };

async function dispatch(request,env) {
  const pending = [];
  const response = await worker.fetch(request,env,{waitUntil:task=>pending.push(task)});
  await Promise.all(pending);
  return response;
}

async function fixture() {
  const db = new DatabaseSync(":memory:");
  db.exec(readFileSync(new URL("schema.sql",import.meta.url),"utf8"));
  const env = {
    DB:{
      prepare:sql=>({bind:(...args)=>({
        run:()=>({meta:db.prepare(sql).run(...args)}), all:()=>({results:db.prepare(sql).all(...args)}),
        first:()=>db.prepare(sql).get(...args)
      })}),
      batch:([read,write])=>[read.all(),write.run()]
    },
    LIMIT:{limit:()=>({success:true})}, JOIN:{limit:()=>({success:true})}, REGISTRATION:{limit:()=>({success:true})}
  };
  const pair = await crypto.subtle.generateKey({name:"ECDSA",namedCurve:"P-256"},true,["sign","verify"]);
  const pub = Buffer.from(await crypto.subtle.exportKey("spki",pair.publicKey)).toString("base64");
  let token = "", count = 0;
  const signed = async (method, value, secret="a", ip="192.0.2.1", path="/v1/rooms", access=token) => {
    const body = JSON.stringify(value);
    const seq = path === "/v1/session" ? 0 : ++count;
    const headers = {"CF-Connecting-IP":ip,"X-RF-Key":pub,"X-RF-Sequence":String(seq)};
    if (seq) headers.Authorization = "Bearer " + access;
    if (body) headers["X-Room-Key"] = secret.repeat(64);
    if (body) headers["Content-Length"]=String(Buffer.byteLength(body));
    const message = ["rfactor1vr/1",method,path,pub,seq ? access : "",seq,headers["X-Room-Key"],body].join("\n");
    const sig = await crypto.subtle.sign({name:"ECDSA",hash:"SHA-256"},pair.privateKey,Buffer.from(message));
    headers["X-RF-Signature"] = Buffer.from(sig).toString("base64");
    return new Request("https://example.test"+path,{method,headers,body});
  };
  const send = async (...args) => dispatch(await signed(...args),env);
  const register = () => send("POST",undefined,"a",undefined,"/v1/session");
  token = (await (await register()).json()).Token;
  assert.match(token,/^[a-f0-9]{64}$/);
  assert.notEqual(db.prepare("SELECT token_hash FROM directory_sessions").get().token_hash,token);
  const list = async () => (await send("GET")).json();
  const join = id => send("GET",undefined,"a",undefined,"/v1/rooms/"+id);
  return {env,db,pub,token,send,signed,register,list,join};
}

test("a valid signature from another installation cannot use a copied token", async () => {
  const {env,token,send} = await fixture();
  const other = await fixture();
  const request = await other.signed("GET",undefined,"a","192.0.2.1","/v1/rooms",token);
  assert.equal((await dispatch(request,env)).status,401);
  assert.equal((await send("GET")).status,200);
});

test("unsigned requests, tampering, replay, expiry, revoked keys and separate limits", async () => {
  const {env,db,pub,send,signed,register,join} = await fixture();
  for (const path of ["/v1/rooms","/v1/rooms/"+room.Id,"/v1/session"]) {
    const res = await dispatch(new Request("https://example.test"+path,{
      method:path.endsWith("session")?"POST":"GET",headers:{"CF-Connecting-IP":"192.0.2.1"}}),env);
    assert.equal(res.status,401);
    assert.equal(res.headers.get("Cache-Control"),"no-store");
  }
  const get = await signed("GET");
  assert.equal((await dispatch(new Request(get.url+"/"+room.Id,get),env)).status,401);
  const put = await signed("PUT",room);
  assert.equal((await dispatch(new Request(put,{body:JSON.stringify({...room,Seats:9})}),env)).status,401);
  const altered = await signed("PUT",room);
  altered.headers.set("X-Room-Key","c".repeat(64));
  assert.equal((await dispatch(altered,env)).status,401);
  const copy = await signed("GET");
  copy.headers.set("X-RF-Key",(await fixture()).pub);
  assert.equal((await dispatch(copy,env)).status,401);
  const original = await signed("GET");
  const replay = await Promise.all([dispatch(original,env),dispatch(original.clone(),env)]);
  assert.deepEqual(replay.map(r=>r.status).sort(),[200,401]);
  env.JOIN.limit = ()=>({success:false});
  assert.equal((await join(room.Id)).status,429);
  assert.equal((await send("GET")).status,200);
  db.prepare("INSERT INTO revoked_keys VALUES(?)").run(pub);
  assert.equal((await send("GET")).status,401);
  assert.equal((await register()).status,403);
  db.exec("DELETE FROM revoked_keys; UPDATE directory_sessions SET expires=0");
  assert.equal((await send("GET")).status,401);
  await worker.scheduled({},env);
  assert.equal(db.prepare("SELECT COUNT(*) AS n FROM directory_sessions").get().n,0);
  env.REGISTRATION.limit = ()=>({success:false});
  assert.equal((await register()).status,429);
  assert.equal(db.prepare("SELECT list_refreshes FROM daily_stats").get().list_refreshes,2);
});

test("only successful list reads count, grouped by UTC date and numeric launcher version", async t => {
  let now = Date.parse("2026-12-14T23:59:59Z");
  t.mock.method(Date,"now",()=>now);
  const {db,env,signed,send,join} = await fixture();
  const refresh = async agent => {
    const request = await signed("GET");
    request.headers.set("User-Agent",agent);
    assert.equal((await dispatch(request,env)).status,200);
  };
  await refresh("rFactor1VR/0.1.31");
  await refresh("rFactor1VR/0.1.31");
  await refresh("rFactor1VR/1.2.3");
  await send("GET"); // Older launcher
  await refresh("rFactor1VR/0.1.31 extra text");
  await refresh("rFactor1VR/0.1.123456789");
  await refresh("other/1.2.3");
  assert.equal((await join(room.Id)).status,404);
  now += 1000;
  await refresh("rFactor1VR/0.1.31");
  assert.deepEqual(db.prepare("SELECT * FROM daily_stats ORDER BY day,version").all().map(row=>({...row})),[
    {day:"2026-12-14",version:"0.1.31",list_refreshes:2,servers_hosted:0},
    {day:"2026-12-14",version:"1.2.3",list_refreshes:1,servers_hosted:0},
    {day:"2026-12-14",version:"unknown",list_refreshes:4,servers_hosted:0},
    {day:"2026-12-15",version:"0.1.31",list_refreshes:1,servers_hosted:0}
  ]);
  now += 89*86400000;
  await worker.scheduled({},env);
  assert.deepEqual(db.prepare("SELECT day FROM daily_stats").all().map(r=>r.day),["2026-12-15"]);
});

test("count each joinable lease once across lobby changes, heartbeats, retries and rehosting", async () => {
  const {db,env,signed,send,list,join,register} = await fixture();
  const publish = async (data,access) => {
    const request = await signed("PUT",data,"a",undefined,"/v1/rooms",access);
    request.headers.set("User-Agent","rFactor1VR/0.1.31");
    return (await dispatch(request,env)).status;
  };
  const hosted = () => db.prepare("SELECT servers_hosted FROM daily_stats WHERE version='0.1.31'").get()?.servers_hosted;
  assert.equal(await publish({...room,Started:false,Ready:1}),200);
  assert.equal(await publish({...room,Started:false,Ready:2}),200);
  assert.equal(await publish({...room,Port:0}),400);
  assert.equal(hosted(),undefined);
  // Independent sessions can arrive in either order without violating the signed sequence.
  const other = (await (await register()).json()).Token;
  assert.deepEqual(await Promise.all([publish(room),publish(room,other)]),[200,200]);
  assert.equal(await publish({...room,Connected:5}),200);
  assert.equal((await send("PUT",room,"b")).status,409);
  assert.equal(hosted(),1);
  const [{Id}] = await list();
  assert.equal((await join(Id)).status,200);
  assert.deepEqual({...db.prepare("SELECT list_refreshes,servers_hosted FROM daily_stats WHERE version='unknown'").get()},
    {list_refreshes:1,servers_hosted:0});
  await send("DELETE",room);
  assert.equal(await publish(room),200);
  assert.equal(hosted(),2);
  db.exec("UPDATE rooms SET expires=0");
  assert.equal(await publish(room),200);
  assert.equal(hosted(),3);
});

test("unavailable counters do not break hosting or browsing", async t => {
  const {db,send,list} = await fixture();
  const warning = t.mock.method(console,"warn",()=>{});
  db.exec("DROP TABLE daily_stats");
  assert.equal((await send("PUT",room)).status,200);
  assert.equal((await list()).length,1);
  assert.equal(warning.mock.callCount(),2);
});

test("host counts, approximate regions and host-to-edge latency remain separate from join addresses", async () => {
  const {env, signed, list, send} = await fixture();
  const publish = async (Connected,cf) => {
    const request = await signed("PUT",{...room,Connected,Region:"ZZ",EdgePing:1,City:"untrusted"});
    Object.defineProperty(request,"cf",{value:cf});
    assert.equal((await dispatch(request,env)).status,200);
    return (await list())[0];
  };
  const {Port,...summary} = room;
  const first = await publish(1,{country:"SI",continent:"EU",city:"Ljubljana",latitude:"46",clientTcpRtt:17.3});
  const Id = first.Id;
  assert.deepEqual(first,{...summary,Id,Connected:1,Region:"EU",EdgePing:17});
  assert.deepEqual(await publish(8,{country:"US",continent:"NA",clientTcpRtt:0,clientQuicRtt:28}),
    {...summary,Id,Connected:8,Region:"US",EdgePing:28});
  assert.deepEqual(await publish(0,{country:"CA",continent:"NA",clientTcpRtt:0}),{...summary,Id,Connected:0,Region:"NA"});
  assert.deepEqual(await publish(null,{}),{...summary,Id,Connected:null});
  for (const Connected of [-1,9,1.5,"2"]) assert.equal((await send("PUT",{...room,Connected})).status,400);
});

test("a waiting lobby has no join address and keeps its listing when the server opens", async () => {
  const {send,list,join} = await fixture();
  const waiting = {...room,Started:false,Ready:2};
  assert.equal((await send("PUT",waiting)).status,200);
  const [entry] = await list();
  assert.equal(entry.Started,false);
  assert.equal(entry.Ready,2);
  assert.ok(!("Port" in entry || "Address" in entry || "LanId" in entry));
  assert.equal((await join(entry.Id)).status,404);
  for (const change of [{Ready:0},{Ready:9},{Connected:1}])
    assert.equal((await send("PUT",{...waiting,...change})).status,400);
  assert.equal((await send("PUT",room)).status,200);
  assert.equal((await list())[0].Id,entry.Id);
  assert.ok(!("LanId" in (await list())[0]));
  assert.equal((await (await join(entry.Id)).json()).LanId,room.Id);
  const other = await send("GET",undefined,"a","192.0.2.2","/v1/rooms/"+entry.Id);
  assert.deepEqual(await other.json(),{Address:"192.0.2.1",Port:room.Port});
});

test("lobby lookup is signed, rate limited and only resolves waiting hosts with a TLS pin", async () => {
  const {env,send,list,join} = await fixture();
  const waiting = {...room,Started:false,Ready:1};
  await send("PUT",waiting);
  const [{Id}] = await list();
  const path = "/v1/rooms/"+Id+"/lobby";
  assert.equal((await join(Id+"/lobby")).status,404);
  assert.equal((await send("PUT",{...waiting,LobbyCertificate:"wrong"})).status,400);
  const pinned = {...waiting,LobbyCertificate:"B".repeat(64),Address:"127.0.0.1",Chat:"private"};
  assert.equal((await send("PUT",pinned)).status,200);
  const [entry] = await list();
  assert.equal(entry.LobbyCertificate,pinned.LobbyCertificate);
  assert.ok(!("Address" in entry || "Chat" in entry || "Port" in entry || "LanId" in entry));
  assert.equal((await dispatch(new Request("https://example.test"+path,{headers:{"CF-Connecting-IP":"192.0.2.1"}}),env)).status,401);
  assert.equal((await join(Id)).status,404);
  assert.deepEqual(await (await send("GET",undefined,"a","192.0.2.2",path)).json(),{Address:"192.0.2.1",Port:room.Port});
  await send("PUT",{...pinned,Started:true});
  assert.equal((await join(Id+"/lobby")).status,404);
  assert.equal((await join(Id)).status,200);
  await send("PUT",pinned);
  env.JOIN.limit=()=>({success:false});
  assert.equal((await join(Id+"/lobby")).status,429);
});

test("event sharing permits only a size, checksum and certificate on a live class-restricted server",async () => {
  const {send,list} = await fixture();
  const Offer = {Bytes:3000,Sha256:"A".repeat(64),Certificate:"D".repeat(64)};
  const live = {...room,CarFilter:"|RC2|RC3",Offer};
  assert.equal((await send("PUT",{...live,Offer:{...Offer,Host:"1.2.3.4",Path:"C:/private"}})).status,200);
  const [entry] = await list();
  assert.deepEqual(entry.Offer,Offer);
  assert.equal(entry.CarFilter,live.CarFilter);
  const vulkan = {...live,Engine:"Vulkan/24/"+"b".repeat(64)};
  assert.equal((await send("PUT",{...vulkan,Started:false,Ready:1,Offer:null})).status,200);
  assert.equal((await list())[0].CarFilter,live.CarFilter);
  assert.equal((await send("PUT",vulkan)).status,200);
  assert.deepEqual((await list())[0].Offer,Offer);
  assert.equal((await send("PUT",{...vulkan,CarFilter:"|RC2|*"})).status,400);
  for (const change of [{Started:false,Ready:1},{CarFilter:"*"}, {CarFilter:"|RC2\nOther"},
    {Offer:{...Offer,Bytes:2**32}},{Offer:{...Offer,Sha256:"bad"}},{CarFilter:null}])
    assert.equal((await send("PUT",{...live,...change})).status,400);
});

test("protected listings, join resolution, ownership, expiry and cleanup", async () => {
  const {env,db,send,list,join} = await fixture();
  assert.equal((await send("PUT",{...room,Address:"10.1.1.1",Password:"abc"})).status,200);
  const [{Id}] = await list();
  const {Port,...summary} = room;
  assert.notEqual(Id,room.Id);
  assert.deepEqual(await list(),[{...summary,Id}]);
  assert.deepEqual(await (await join(Id)).json(),{Address:"192.0.2.1",Port,LanId:room.Id});
  assert.equal((await send("PUT",{...room,Id},"b","192.0.2.2")).status,200);
  assert.equal(new Set((await list()).map(r=>r.Id)).size,2);
  assert.deepEqual(await (await join(Id)).json(),{Address:"192.0.2.1",Port,LanId:room.Id});
  await send("DELETE",room,"b","192.0.2.2");
  assert.equal((await join(room.Id)).status,404);
  assert.equal((await send("PUT",room,"b")).status,409);
  await send("DELETE",room,"b");
  assert.equal((await list()).length,1);
  assert.equal((await send("PUT",{...room,Mode:"Co-op",Engine:"Vulkan/22/"+"b".repeat(64)})).status,200);
  assert.equal((await list())[0].Mode,"Co-op");
  assert.equal((await list())[0].Id,Id);
  for (const change of [{Started:false},{Port:0},{Engine:"other"},{Series:"C:/x"},{Weather:7},{Mode:"?"},{Name:"x\ny"}])
    assert.equal((await send("PUT",{...room,...change})).status,400);
  assert.equal((await send("PUT",room,"a","127.0.0.1")).status,400);
  assert.equal((await send("PUT",room,"a","::1")).status,400);
  await send("DELETE",room);
  assert.deepEqual(await list(),[]);
  assert.equal((await join(Id)).status,404);
  for(let i=0;i<5;i++) assert.equal((await send("PUT",{...room,Port:34397+i})).status,i<4?200:409);
  assert.equal((await send("PUT",room)).status,200); // The fourth active room can renew.
  db.exec("UPDATE rooms SET expires=0 WHERE port=34397");
  assert.equal((await join(Id)).status,404);
  assert.equal((await send("PUT",{...room,Port:34401})).status,200);
  assert.equal((await send("PUT",room)).status,409); // Expired rows awaiting cleanup have no reserved slot.
  assert.equal(db.prepare("SELECT servers_hosted FROM daily_stats").get().servers_hosted,7);
  assert.equal((await list()).length,4);
  db.exec("UPDATE rooms SET expires=0");
  assert.deepEqual(await list(),[]);
  assert.equal((await send("PUT",room,"b")).status,200);
  await worker.scheduled({},env);
  assert.equal(db.prepare("SELECT COUNT(*) AS n FROM rooms").get().n,1);
  env.LIMIT.limit = ()=>({success:false});
  assert.equal((await send("GET")).status,429);
});
