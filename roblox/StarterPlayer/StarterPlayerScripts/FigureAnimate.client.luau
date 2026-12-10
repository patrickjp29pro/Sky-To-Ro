--!strict
-- Sky-To-Ro: plays Idle/Walk/Run/Jump/Fall on the local player's figure character.
-- Reads Animation objects from the character's "Animations" folder (see FigureSpawner). Runs on the
-- client because the client owns its character's physics and Humanoid state.

local Players = game:GetService("Players")
local player = Players.LocalPlayer

local connections: { RBXScriptConnection } = {}

local function clear()
	for _, c in connections do
		c:Disconnect()
	end
	table.clear(connections)
end

local function setup(character: Model)
	clear()
	if player:GetAttribute("ActiveFigure") == nil then
		return -- normal avatar: Roblox's default Animate script handles it
	end
	local humanoid = character:WaitForChild("Humanoid", 5) :: Humanoid?
	local animFolder = character:FindFirstChild("Animations")
	if not humanoid or not animFolder then
		return
	end
	local animator = humanoid:FindFirstChildOfClass("Animator") or Instance.new("Animator")
	animator.Parent = humanoid

	local tracks: { [string]: AnimationTrack } = {}
	for _, name in { "Idle", "Walk", "Run", "Jump", "Fall" } do
		local anim = animFolder:FindFirstChild(name)
		if anim and anim:IsA("Animation") then
			local track = animator:LoadAnimation(anim)
			track.Looped = name ~= "Jump"
			tracks[name] = track
		end
	end

	local current: AnimationTrack? = nil
	local function switchTo(name: string)
		local track = tracks[name]
		if not track or track == current then
			return
		end
		if current then
			current:Stop(0.2)
		end
		track:Play(0.2)
		current = track
	end

	table.insert(connections, humanoid.Running:Connect(function(speed)
		if speed < 0.5 then
			switchTo("Idle")
		elseif speed < 12 or not tracks.Run then
			switchTo("Walk")
		else
			switchTo("Run")
		end
	end))
	table.insert(connections, humanoid.Jumping:Connect(function(active)
		if active then
			switchTo("Jump")
		end
	end))
	table.insert(connections, humanoid.FreeFalling:Connect(function(active)
		if active then
			switchTo("Fall")
		end
	end))
	switchTo("Idle")
end

player.CharacterAdded:Connect(function(character)
	task.defer(setup, character) -- let the ActiveFigure attribute replicate first
end)
if player.Character then
	setup(player.Character)
end
