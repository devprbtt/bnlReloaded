using BNLReloadedServer.BaseTypes;
using BNLReloadedServer.Database;

namespace BNLReloadedServer.ServerTypes;

/// <summary>
/// Offline bot mode support: fabricates lobby states for server-driven bot players that
/// join custom games. Bots never connect a client — the zone spawns and (later) drives
/// their units itself.
/// </summary>
public static class BotSupport
{
    public const uint BotPlayerIdBase = 900001;
    public const int MaxBotCount = 9;
    private const int MaxLobbyPlayers = 10;

    private static readonly Random Rng = new();
    private static readonly IReadOnlyDictionary<HeroClassType, int> PreferredFivePlayerComposition =
        new Dictionary<HeroClassType, int>
        {
            [HeroClassType.Brains] = 2,
            [HeroClassType.Brawn] = 2,
            [HeroClassType.Skills] = 1
        };

    public static bool IsBotId(uint playerId) => playerId >= BotPlayerIdBase;

    /// <summary>Builds bot lobby states, filling the team with fewer players first.</summary>
    public static List<PlayerLobbyState> CreateBots(ICollection<PlayerLobbyState> players, int botCount)
    {
        var bots = new List<PlayerLobbyState>();
        botCount = Math.Clamp(botCount, 0, Math.Min(MaxBotCount, MaxLobbyPlayers - players.Count));
        if (botCount == 0)
            return bots;

        var heroes = CatalogueHelper.GetHeroes()
            .Select(key => (Key: key, Class: GetHeroClass(key)))
            .Where(hero => hero.Class.HasValue)
            .ToList();
        if (heroes.Count == 0)
            return bots;

        var team1 = players.Count(p => p.Team == TeamType.Team1);
        var team2 = players.Count(p => p.Team == TeamType.Team2);
        var teamClasses = new Dictionary<TeamType, Dictionary<HeroClassType, int>>
        {
            [TeamType.Team1] = CountClasses(players.Where(player => player.Team == TeamType.Team1)),
            [TeamType.Team2] = CountClasses(players.Where(player => player.Team == TeamType.Team2))
        };

        for (var i = 0; i < botCount; i++)
        {
            TeamType team;
            if (team1 <= team2)
            {
                team = TeamType.Team1;
                team1++;
            }
            else
            {
                team = TeamType.Team2;
                team2++;
            }

            var preferredClass = ChooseClass(teamClasses[team]);
            var classHeroes = heroes.Where(hero => hero.Class == preferredClass).ToList();
            var heroKey = (classHeroes.Count > 0 ? classHeroes : heroes)[Rng.Next(classHeroes.Count > 0 ? classHeroes.Count : heroes.Count)].Key;
            teamClasses[team][preferredClass]++;
            bots.Add(CreateBotLobbyState(BotPlayerIdBase + (uint)i, GetHeroBotName(heroKey), heroKey, team));
        }

        return bots;
    }

    private static Dictionary<HeroClassType, int> CountClasses(IEnumerable<PlayerLobbyState> players)
    {
        var counts = PreferredFivePlayerComposition.Keys.ToDictionary(heroClass => heroClass, _ => 0);
        foreach (var player in players)
        {
            if (GetHeroClass(player.Hero) is { } heroClass && counts.ContainsKey(heroClass))
                counts[heroClass]++;
        }
        return counts;
    }

    private static HeroClassType ChooseClass(IReadOnlyDictionary<HeroClassType, int> counts) =>
        PreferredFivePlayerComposition.Keys
            .OrderByDescending(heroClass => PreferredFivePlayerComposition[heroClass] - counts[heroClass])
            .ThenBy(heroClass => counts[heroClass])
            .ThenBy(_ => Rng.Next())
            .First();

    private static HeroClassType? GetHeroClass(Key heroKey) =>
        (heroKey.GetCard<CardUnit>()?.Data as UnitDataPlayer)?.Class.GetCard<CardHeroClass>()?.Type;

    private static string GetHeroBotName(Key heroKey)
    {
        var hero = heroKey.GetCard<CardUnit>();
        var english = hero?.Name?.Data?.GetValueOrDefault(Locale.en);
        var name = english?.Translation ?? english?.Original ?? hero?.Name?.Text;
        if (!string.IsNullOrWhiteSpace(name))
            return $"Bot {name}";

        var id = hero?.Id ?? "Hero";
        const string prefix = "unit_hero_";
        if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            id = id[prefix.Length..];
        id = id.Replace('_', ' ');
        return $"Bot {System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id)}";
    }

    // Modeled on PlayerDatabase.GetDummyPlayerLobbyInfo but fully catalogue-driven:
    // bot ids have no profile, and GetPlayerProfile would fire a region request for them.
    private static PlayerLobbyState CreateBotLobbyState(uint botId, string name, Key heroKey, TeamType team)
    {
        var loadout = Databases.PlayerDatabase.GetLoadoutForHero(botId, heroKey, true);
        var deviceLevels = Databases.PlayerDatabase.GetDeviceLevels(botId);
        return new PlayerLobbyState
        {
            PlayerId = botId,
            SteamId = null,
            Nickname = name,
            SquadId = null,
            Role = PlayerRoleType.None,
            PlayerLevel = 1,
            SelectedBadges = null,
            Team = team,
            Hero = heroKey,
            Devices = loadout.Devices,
            Perks = loadout.Perks,
            RestrictedHeroes = [],
            SkinKey = loadout.SkinKey,
            Ready = true,
            CanLoadout = false,
            Status = LobbyStatus.Online,
            LookingForFriends = false,
            DeviceLevels = deviceLevels
        };
    }
}
