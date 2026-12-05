// Sky-To-Ro relay: carries Skylanders figure state from a player's PC (the bridge) to the Roblox game server.
//
// Pairing:  game server  POST /game/pair    {userId}            -> {code, expiresIn}   (shown to the player)
//           bridge       POST /bridge/claim  {code}              -> {token, userId}     (player types the code)
// Figures:  bridge       PUT  /bridge/figures {figures:[...]}    (Bearer token; full snapshot, resent every ~30 s)
// Delivery: game server  POST /game/poll    {users:{id:version}} -> {users:{id:{version,figures,lastSeen}}}
//           Long-poll: answers as soon as any listed user has a newer version, or after `wait` seconds.
//
// Game endpoints need header x-game-secret matching the GAME_SECRET secret.
// All state lives in one Durable Object ("main"), which is plenty for testing and small games.

import { DurableObject } from "cloudflare:workers";

const CODE_ALPHABET = "BCDFGHJKLMNPQRSTVWXZ23456789"; // no vowels (no accidental words), no 0/O/1/I
const CODE_LENGTH = 6;
const CODE_TTL_MS = 10 * 60 * 1000;
const MAX_WAIT_S = 25;
const MAX_FIGURES = 32;
const MAX_POLL_USERS = 200;

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (url.pathname === "/" || url.pathname === "/health") return json({ ok: true, service: "sky-to-ro-relay" });

    if (url.pathname.startsWith("/game/")) {
      const secret = request.headers.get("x-game-secret");
      if (!env.GAME_SECRET || !secret || !timingSafeEqual(secret, env.GAME_SECRET)) return json({ error: "bad game secret" }, 401);
    }
    const hub = env.HUB.get(env.HUB.idFromName("main"));
    return hub.fetch(request);
  },
};

export class Hub extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    this.waiters = new Set(); // {userIds:Set<string>, wake:()=>void}
  }

  async fetch(request) {
    const url = new URL(request.url);
    const route = `${request.method} ${url.pathname}`;
    try {
      switch (route) {
        case "POST /game/pair": return await this.gamePair(await body(request));
        case "POST /game/poll": return await this.gamePoll(await body(request));
        case "POST /bridge/claim": return await this.bridgeClaim(await body(request));
        case "PUT /bridge/figures": return await this.bridgeFigures(request, await body(request));
        default: return json({ error: "not found" }, 404);
      }
    } catch (e) {
      if (e instanceof HttpError) return json({ error: e.message }, e.status);
      throw e;
    }
  }

  async gamePair({ userId }) {
    const uid = parseUserId(userId);
    let code;
    for (let i = 0; i < 10; i++) {
      code = randomCode();
      if (!(await this.ctx.storage.get(`pair:${code}`))) break;
    }
    await this.ctx.storage.put(`pair:${code}`, { userId: uid, expires: Date.now() + CODE_TTL_MS });
    return json({ code, expiresIn: CODE_TTL_MS / 1000 });
  }

  async bridgeClaim({ code }) {
    if (typeof code !== "string") throw new HttpError(400, "code required");
    code = code.trim().toUpperCase().replace(/[^A-Z0-9]/g, "");
    const pair = await this.ctx.storage.get(`pair:${code}`);
    if (!pair || pair.expires < Date.now()) throw new HttpError(404, "code not found or expired");
    await this.ctx.storage.delete(`pair:${code}`);
    const token = randomToken();
    await this.ctx.storage.put(`token:${token}`, pair.userId);
    // Re-pairing replaces the user's old token so only one bridge feeds them.
    const user = (await this.ctx.storage.get(`user:${pair.userId}`)) ?? { version: 0, figures: [], lastSeen: 0 };
    if (user.token) await this.ctx.storage.delete(`token:${user.token}`);
    user.token = token;
    user.version += 1;
    user.figures = [];
    user.lastSeen = Date.now();
    await this.ctx.storage.put(`user:${pair.userId}`, user);
    this.wake(pair.userId);
    return json({ token, userId: pair.userId });
  }

  async bridgeFigures(request, { figures }) {
    const auth = request.headers.get("authorization") ?? "";
    const token = auth.startsWith("Bearer ") ? auth.slice(7) : "";
    const userId = token && (await this.ctx.storage.get(`token:${token}`));
    if (!userId) throw new HttpError(401, "unknown token; pair again");
    const clean = validateFigures(figures);
    const user = await this.ctx.storage.get(`user:${userId}`);
    user.lastSeen = Date.now();
    const changed = JSON.stringify(clean) !== JSON.stringify(user.figures);
    if (changed) { user.figures = clean; user.version += 1; }
    await this.ctx.storage.put(`user:${userId}`, user);
    if (changed) this.wake(userId);
    return json({ ok: true, version: user.version, changed });
  }

  async gamePoll({ users, wait }) {
    if (!users || typeof users !== "object") throw new HttpError(400, "users map required");
    const entries = Object.entries(users).slice(0, MAX_POLL_USERS).map(([id, v]) => [String(parseUserId(id)), Number(v) || 0]);
    const waitMs = Math.min(Math.max(Number(wait) || 0, 0), MAX_WAIT_S) * 1000;

    const collect = async () => {
      const out = {};
      for (const [id, known] of entries) {
        const u = await this.ctx.storage.get(`user:${id}`);
        if (u && u.version > known) out[id] = { version: u.version, figures: u.figures, lastSeen: u.lastSeen };
      }
      return out;
    };

    let changed = await collect();
    if (Object.keys(changed).length === 0 && waitMs > 0 && entries.length > 0) {
      await new Promise((resolve) => {
        const waiter = { userIds: new Set(entries.map(([id]) => id)), wake: () => { clearTimeout(timer); this.waiters.delete(waiter); resolve(); } };
        const timer = setTimeout(waiter.wake, waitMs);
        this.waiters.add(waiter);
      });
      changed = await collect();
    }
    return json({ users: changed, now: Date.now() });
  }

  wake(userId) {
    for (const w of [...this.waiters]) if (w.userIds.has(String(userId))) w.wake();
  }
}

// ---- helpers ----
class HttpError extends Error { constructor(status, message) { super(message); this.status = status; } }

function json(data, status = 200) {
  return new Response(JSON.stringify(data), { status, headers: { "content-type": "application/json" } });
}

async function body(request) {
  const text = await request.text();
  if (text.length > 16384) throw new HttpError(413, "body too large");
  if (!text) return {};
  try { return JSON.parse(text); } catch { throw new HttpError(400, "invalid JSON"); }
}

function parseUserId(v) {
  const n = Number(v);
  if (!Number.isSafeInteger(n) || n <= 0) throw new HttpError(400, "userId must be a positive integer");
  return n;
}

function validateFigures(figures) {
  if (!Array.isArray(figures) || figures.length > MAX_FIGURES) throw new HttpError(400, `figures must be an array of at most ${MAX_FIGURES}`);
  const int = (v, max) => { const n = Number(v); if (!Number.isInteger(n) || n < 0 || n > max) throw new HttpError(400, "bad figure field"); return n; };
  return figures
    .map((f) => ({
      portal: int(f?.portal, 16),
      slot: int(f?.slot, 15),
      characterId: int(f?.characterId, 0xffff),
      variant: int(f?.variant, 0xffff),
      serial: /^[0-9A-F]{8}$/.test(String(f?.serial ?? "").toUpperCase()) ? String(f.serial).toUpperCase() : (() => { throw new HttpError(400, "serial must be 8 hex digits"); })(),
    }))
    .sort((a, b) => a.portal - b.portal || a.slot - b.slot);
}

function randomCode() {
  const bytes = crypto.getRandomValues(new Uint8Array(CODE_LENGTH));
  return Array.from(bytes, (b) => CODE_ALPHABET[b % CODE_ALPHABET.length]).join("");
}

function randomToken() {
  const bytes = crypto.getRandomValues(new Uint8Array(24));
  return Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
}

function timingSafeEqual(a, b) {
  if (a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return diff === 0;
}
