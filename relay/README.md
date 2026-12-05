# Sky-To-Ro relay

Cloudflare Worker + Durable Object that carries figure state from the bridge app to Roblox game servers.

| Who | Call | Purpose |
| --- | --- | --- |
| Game server | `POST /game/pair {userId}` | Get a 6-character code to show the player (10 min) |
| Bridge | `POST /bridge/claim {code}` | Swap the code for a token (saved on the PC) |
| Bridge | `PUT /bridge/figures {figures:[...]}` | Full figure snapshot, on change and every 30 s |
| Game server | `POST /game/poll {users:{id:version}, wait}` | Long-poll: returns as soon as any listed player's figures change |

Game calls need the `x-game-secret` header.

## Run locally

    npm install
    echo GAME_SECRET=dev-secret > .dev.vars
    npx wrangler dev
    npm test            # in another terminal

## Deploy

    npx wrangler login
    npx wrangler deploy
    npx wrangler secret put GAME_SECRET
