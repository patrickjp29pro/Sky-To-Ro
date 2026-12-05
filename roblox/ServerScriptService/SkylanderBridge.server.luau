--!strict
-- Sky-To-Ro: receives each player's Skylanders figures from the relay.
--
-- Setup (Studio):
--   1. Game Settings > Security > Allow HTTP Requests: ON.
--   2. Put this Script in ServerScriptService.
--   3. Game secret: add a secret named "relay_game_secret" (Creator Hub > your experience > Secrets, and
--      Game Settings > Security > Secrets for Studio testing), restricted to the relay's domain.
--      For quick local testing only, you can instead set DEV_SECRET below. Never publish with it set.
--
-- What it does: shows unpaired players a 6-character code to type into the bridge app, long-polls the
-- relay for figure changes, and fires ServerStorage.SkylanderEvents.FiguresChanged(player, figures).

local HttpService = game:GetService("HttpService")
local Players = game:GetService("Players")
local ServerStorage = game:GetService("ServerStorage")

local RELAY_URL = "https://sky-to-ro-relay.REPLACE-ME.workers.dev"
local DEV_SECRET: string? = nil
local POLL_WAIT_SECONDS = 20
local STALE_SECONDS = 75 -- the bridge resends every 30 s; older than this means the bridge is closed

export type Figure = { portal: number, slot: number, characterId: number, variant: number, serial: string }

local events = Instance.new("Folder")
events.Name = "SkylanderEvents"
local figuresChanged = Instance.new("BindableEvent")
figuresChanged.Name = "FiguresChanged"
figuresChanged.Parent = events
events.Parent = ServerStorage

local secret: any = DEV_SECRET
if not secret then
	local ok, result = pcall(function()
		return HttpService:GetSecret("relay_game_secret")
	end)
	if ok then
		secret = result
	else
		warn("[SkylanderBridge] No relay_game_secret and no DEV_SECRET; bridge disabled:", result)
		return
	end
end

local versions: { [number]: number } = {} -- userId -> last version seen
local codeLabels: { [number]: TextLabel } = {}

local function request(path: string, body: { [string]: any }): any?
	local ok, response = pcall(function()
		return HttpService:RequestAsync({
			Url = RELAY_URL .. path,
			Method = "POST",
			Headers = { ["Content-Type"] = "application/json", ["x-game-secret"] = secret },
			Body = HttpService:JSONEncode(body),
		})
	end)
	if not ok then
		warn("[SkylanderBridge] request failed:", path, response)
		return nil
	end
	if not response.Success then
		warn("[SkylanderBridge]", path, response.StatusCode, response.Body)
		return nil
	end
	return HttpService:JSONDecode(response.Body)
end

local function showCode(player: Player, text: string?)
	local label = codeLabels[player.UserId]
	if not text then
		if label and label.Parent then
			(label.Parent :: Instance):Destroy()
		end
		codeLabels[player.UserId] = nil
		return
	end
	if not label then
		local gui = Instance.new("ScreenGui")
		gui.Name = "SkylanderPairing"
		gui.ResetOnSpawn = false
		local newLabel = Instance.new("TextLabel")
		newLabel.Size = UDim2.fromScale(0.5, 0.12)
		newLabel.Position = UDim2.fromScale(0.25, 0.05)
		newLabel.BackgroundTransparency = 0.3
		newLabel.TextScaled = true
		newLabel.Font = Enum.Font.GothamBold
		newLabel.Parent = gui
		gui.Parent = player:WaitForChild("PlayerGui")
		codeLabels[player.UserId] = newLabel
		label = newLabel
	end
	(label :: TextLabel).Text = text
end

local function applyUpdate(userId: number, data: any)
	versions[userId] = data.version
	local player = Players:GetPlayerByUserId(userId)
	if not player then
		return
	end
	local ageSeconds = (DateTime.now().UnixTimestampMillis - data.lastSeen) / 1000
	local figures: { Figure } = if ageSeconds > STALE_SECONDS then {} else data.figures
	showCode(player, nil)
	player:SetAttribute("SkylanderBridge", if ageSeconds > STALE_SECONDS then "offline" else "connected")
	local names = {}
	for _, f in figures do
		table.insert(names, string.format("P%d/S%d id=%d variant=0x%04X serial=%s", f.portal, f.slot, f.characterId, f.variant, f.serial))
	end
	print(string.format("[SkylanderBridge] %s: %d figure(s) %s", player.Name, #figures, table.concat(names, ", ")))
	figuresChanged:Fire(player, figures)
end

local function startPairing(player: Player)
	while player.Parent == Players and versions[player.UserId] == 0 do
		local result = request("/game/pair", { userId = player.UserId })
		if result then
			showCode(player, "Skylanders: run the bridge app and enter code  " .. result.code)
			local expires = os.clock() + (result.expiresIn - 15)
			while os.clock() < expires and player.Parent == Players and versions[player.UserId] == 0 do
				task.wait(1)
			end
		else
			task.wait(10)
		end
	end
end

local function onPlayerAdded(player: Player)
	versions[player.UserId] = 0
	-- Quick check without waiting: has this player paired a bridge before?
	local result = request("/game/poll", { users = { [tostring(player.UserId)] = 0 }, wait = 0 })
	local data = result and result.users[tostring(player.UserId)]
	if data then
		applyUpdate(player.UserId, data)
	else
		startPairing(player)
	end
end

Players.PlayerAdded:Connect(onPlayerAdded)
for _, p in Players:GetPlayers() do
	task.spawn(onPlayerAdded, p)
end
Players.PlayerRemoving:Connect(function(player)
	versions[player.UserId] = nil
	codeLabels[player.UserId] = nil
end)

-- One long-poll for every player in this server.
task.spawn(function()
	while true do
		local users = {}
		local any = false
		for userId, version in versions do
			users[tostring(userId)] = version
			any = true
		end
		if not any then
			task.wait(1)
			continue
		end
		local result = request("/game/poll", { users = users, wait = POLL_WAIT_SECONDS })
		if result then
			for id, data in result.users do
				local userId = tonumber(id) :: number
				if versions[userId] ~= nil then
					applyUpdate(userId, data)
				end
			end
		else
			task.wait(5)
		end
	end
end)
