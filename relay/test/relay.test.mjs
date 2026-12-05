// Run against a local relay: `npx wrangler dev` (with GAME_SECRET=dev-secret in .dev.vars), then `npm test`.
import { test } from "node:test";
import assert from "node:assert/strict";

const BASE = process.env.RELAY_URL ?? "http://localhost:8787";
const SECRET = process.env.GAME_SECRET ?? "dev-secret";
const game = (path, body) => fetch(BASE + path, { method: "POST", headers: { "x-game-secret": SECRET, "content-type": "application/json" }, body: JSON.stringify(body) });
const userId = 1000 + Math.floor(Math.random() * 1e6);

test("game endpoints reject a wrong secret", async () => {
  const r = await fetch(BASE + "/game/pair", { method: "POST", headers: { "x-game-secret": "nope" }, body: "{}" });
  assert.equal(r.status, 401);
});

test("pair, push figures, long-poll wakes on change", async () => {
  const { code } = await (await game("/game/pair", { userId })).json();
  assert.match(code, /^[A-Z0-9]{6}$/);

  const claim = await fetch(BASE + "/bridge/claim", { method: "POST", body: JSON.stringify({ code: code.toLowerCase() }) });
  const { token, userId: claimed } = await claim.json();
  assert.equal(claimed, userId);
  assert.equal((await fetch(BASE + "/bridge/claim", { method: "POST", body: JSON.stringify({ code }) })).status, 404, "code is single-use");

  let res = await (await game("/game/poll", { users: { [userId]: 0 } })).json();
  const v1 = res.users[userId].version;
  assert.deepEqual(res.users[userId].figures, []);

  const started = Date.now();
  const poll = game("/game/poll", { users: { [userId]: v1 }, wait: 10 }).then((r) => r.json());
  await new Promise((r) => setTimeout(r, 500));
  const put = await fetch(BASE + "/bridge/figures", {
    method: "PUT", headers: { authorization: `Bearer ${token}` },
    body: JSON.stringify({ figures: [{ portal: 2, slot: 0, characterId: 9, variant: 0, serial: "1683005f" }] }),
  });
  assert.equal(put.status, 200);
  res = await poll;
  assert.ok(Date.now() - started < 3000, "long-poll returned promptly after the change");
  assert.equal(res.users[userId].figures[0].characterId, 9);
  assert.equal(res.users[userId].figures[0].serial, "1683005F");

  const same = await (await fetch(BASE + "/bridge/figures", { method: "PUT", headers: { authorization: `Bearer ${token}` }, body: JSON.stringify({ figures: [{ portal: 2, slot: 0, characterId: 9, variant: 0, serial: "1683005F" }] }) })).json();
  assert.equal(same.changed, false, "resending the same snapshot does not bump the version");

  const t0 = Date.now();
  res = await (await game("/game/poll", { users: { [userId]: res.users[userId].version }, wait: 1 })).json();
  assert.deepEqual(res.users, {});
  assert.ok(Date.now() - t0 >= 900, "empty poll waits");
});

test("bridge rejects bad tokens and bad figures", async () => {
  assert.equal((await fetch(BASE + "/bridge/figures", { method: "PUT", headers: { authorization: "Bearer x" }, body: '{"figures":[]}' })).status, 401);
  const { code } = await (await game("/game/pair", { userId: userId + 1 })).json();
  const { token } = await (await fetch(BASE + "/bridge/claim", { method: "POST", body: JSON.stringify({ code }) })).json();
  const bad = await fetch(BASE + "/bridge/figures", { method: "PUT", headers: { authorization: `Bearer ${token}` }, body: JSON.stringify({ figures: [{ portal: 1, slot: 99, characterId: 1, variant: 0, serial: "00000000" }] }) });
  assert.equal(bad.status, 400);
});
