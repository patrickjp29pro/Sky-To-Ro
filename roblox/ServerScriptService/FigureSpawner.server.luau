--!strict
-- Sky-To-Ro: turns the figure on a player's portal into their in-game character.
--
-- Model-agnostic. For each character ID, put a Model in ServerStorage.FigureModels named after the ID
-- (for example "9"). The model needs:
--   * a Humanoid
--   * a part named HumanoidRootPart, set as the model's PrimaryPart
--   * optional: a Folder named "Animations" holding Animation objects named Idle, Walk, Run, Jump, Fall
--     (any you leave out are skipped)
-- Models can be rigged with Motor6Ds or Bones (skinned MeshParts). FigureAnimate (StarterPlayerScripts)
-- plays the animations on the client.
-- If no model exists for an ID, a plain placeholder block figure is used so pairing can still be tested.
--
-- Swapping models later never touches this script: replace the Model in FigureModels and you're done.

local Players = game:GetService("Players")
local ServerStorage = game:GetService("ServerStorage")

type Figure = { portal: number, slot: number, characterId: number, variant: number, serial: string }

local events = ServerStorage:WaitForChild("SkylanderEvents")
local figuresChanged = events:WaitForChild("FiguresChanged") :: BindableEvent

local modelsFolder = ServerStorage:FindFirstChild("FigureModels")
if not modelsFolder then
	local folder = Instance.new("Folder")
	folder.Name = "FigureModels"
	folder.Parent = ServerStorage
	modelsFolder = folder
end

local activeFigure: { [number]: number } = {} -- userId -> characterId currently in use

local function makePlaceholder(characterId: number): Model
	local model = Instance.new("Model")
	model.Name = "Placeholder_" .. characterId

	local root = Instance.new("Part")
	root.Name = "HumanoidRootPart"
	root.Size = Vector3.new(2, 2, 1)
	root.Transparency = 1
	root.CanCollide = false
	root.Parent = model

	local body = Instance.new("Part")
	body.Name = "Body"
	body.Size = Vector3.new(2, 3, 1.5)
	body.Color = Color3.fromHSV((characterId * 0.137) % 1, 0.6, 0.9)
	body.Parent = model

	local weld = Instance.new("Motor6D")
	weld.Part0 = root
	weld.Part1 = body
	weld.C0 = CFrame.new(0, 0.5, 0)
	weld.Parent = root

	local humanoid = Instance.new("Humanoid")
	humanoid.HipHeight = 1
	humanoid.DisplayName = "Figure " .. characterId
	humanoid.Parent = model

	model.PrimaryPart = root
	return model
end

local function becomeFigure(player: Player, characterId: number)
	local template = (modelsFolder :: Folder):FindFirstChild(tostring(characterId))
	local model: Model
	if template and template:IsA("Model") then
		model = template:Clone()
	else
		model = makePlaceholder(characterId)
	end
	model.Name = player.Name

	local oldCharacter = player.Character
	local spawnAt = if oldCharacter and oldCharacter.PrimaryPart
		then oldCharacter.PrimaryPart.CFrame
		else CFrame.new(0, 10, 0)

	model:PivotTo(spawnAt)
	player:SetAttribute("ActiveFigure", characterId) -- set before Character so the client sees it
	player.Character = model
	model.Parent = workspace
	if oldCharacter then
		oldCharacter:Destroy()
	end
end

local function onFiguresChanged(player: Player, figures: { Figure })
	-- First figure by portal, then slot, is the active one.
	table.sort(figures, function(a, b)
		return if a.portal == b.portal then a.slot < b.slot else a.portal < b.portal
	end)
	local wanted = figures[1] and figures[1].characterId
	if wanted == activeFigure[player.UserId] then
		return
	end
	activeFigure[player.UserId] = wanted
	if wanted then
		becomeFigure(player, wanted)
	else
		player:SetAttribute("ActiveFigure", nil)
		player:LoadCharacter() -- back to the normal avatar
	end
end

figuresChanged.Event:Connect(onFiguresChanged)

Players.PlayerRemoving:Connect(function(player)
	activeFigure[player.UserId] = nil
end)
