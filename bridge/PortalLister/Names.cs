namespace SkyToRo.PortalLister;

/// <summary>Lookup tables. Character names are from memory of community ID lists and still need checking
/// against real figures; the raw ID is always printed alongside.</summary>
internal static class Names
{
    private static readonly Dictionary<int, string> Characters = new()
    {
        // Spyro's Adventure
        [0] = "Whirlwind", [1] = "Sonic Boom", [2] = "Warnado", [3] = "Lightning Rod",
        [4] = "Bash", [5] = "Terrafin", [6] = "Dino-Rang", [7] = "Prism Break",
        [8] = "Sunburn", [9] = "Eruptor", [10] = "Ignitor", [11] = "Flameslinger",
        [12] = "Zap", [13] = "Wham-Shell", [14] = "Gill Grunt", [15] = "Slam Bam",
        [16] = "Spyro", [17] = "Voodood", [18] = "Double Trouble", [19] = "Trigger Happy",
        [20] = "Drobot", [21] = "Drill Sergeant", [22] = "Boomer", [23] = "Wrecking Ball",
        [24] = "Camo", [25] = "Zook", [26] = "Stealth Elf", [27] = "Stump Smash",
        [28] = "Dark Spyro", [29] = "Hex", [30] = "Chop Chop", [31] = "Ghost Roaster",
        [32] = "Cynder",
        // Giants
        [100] = "Jet-Vac", [101] = "Swarm", [102] = "Crusher", [103] = "Flashwing",
        [104] = "Hot Head", [105] = "Hot Dog", [106] = "Chill", [107] = "Thumpback",
        [108] = "Pop Fizz", [109] = "Ninjini", [110] = "Bouncer", [111] = "Sprocket",
        [112] = "Tree Rex", [113] = "Shroomboom", [114] = "Eye-Brawl", [115] = "Fright Rider",
    };

    public static string Character(int id) =>
        Characters.TryGetValue(id, out var n) ? n
        : id >= 200 && id < 300 ? "magic item or adventure pack"
        : "unknown figure";

    private static readonly Dictionary<(byte, byte), string> Models = new()
    {
        [(0x01, 0x29)] = "Spyro's Adventure, Wii/PS3 wireless",
        [(0x01, 0x28)] = "Spyro's Adventure, Xbox 360",
        [(0x01, 0x2C)] = "Spyro's Adventure, PC/Mac",
        [(0x01, 0x3C)] = "Giants",
        [(0x01, 0x3D)] = "Giants",
        [(0x02, 0x03)] = "SWAP Force",
        [(0x02, 0x18)] = "Trap Team",
        [(0x02, 0x1B)] = "Trap Team",
        [(0x02, 0x0A)] = "SuperChargers or Imaginators",
    };

    public static string PortalModel(byte[]? reset) =>
        reset != null && Models.TryGetValue((reset[1], reset[2]), out var n) ? n : "model not in list";
}
