using System.Text.Json.Serialization;
using BNLReloadedServer.BaseTypes;
using CouchDB.Driver.Types;

namespace BNLReloadedServer.Database;

public class PlayerDocument : CouchDocument
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "player";

    [JsonPropertyName("steam_id")]
    public ulong SteamId { get; set; }

    [JsonPropertyName("player_id")]
    public uint PlayerId { get; set; }

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("role")]
    public PlayerRole PlayerRole { get; set; } = PlayerRole.User;

    [JsonPropertyName("region")]
    public string? Region { get; set; }

    [JsonPropertyName("rating_mean")]
    public double RatingMean { get; set; } = 25;

    [JsonPropertyName("rating_dev")]
    public double RatingDeviation { get; set; } = 25.0 / 3.0;

    [JsonPropertyName("rating_volatility")]
    public double RatingVolatility { get; set; } = 0.06;

    [JsonPropertyName("league_info")]
    public LeagueDocument? LeagueInfo { get; set; }

    [JsonPropertyName("progression")]
    public ProgressionDocument Progression { get; set; } = new();

    [JsonPropertyName("looking_for_friends")]
    public bool LookingForFriends { get; set; }

    [JsonPropertyName("badge_info")]
    public Dictionary<string, List<string>> BadgeInfo { get; set; } = new();

    [JsonPropertyName("last_played_hero")]
    public string? LastPlayedHero { get; set; }

    [JsonPropertyName("loadout_data")]
    public Dictionary<string, LoadoutDocument> LoadoutData { get; set; } = new();

    [JsonPropertyName("hero_stats")]
    public List<HeroStatsDocument> HeroStats { get; set; } = [];

    [JsonPropertyName("match_history")]
    public List<MatchHistoryDocument> MatchHistory { get; set; } = [];

    [JsonPropertyName("tutorial_tokens")]
    public int TutorialTokens { get; set; }

    [JsonPropertyName("time_trial_info")]
    public TimeTrialDocument TimeTrialInfo { get; set; } = new();

    [JsonPropertyName("matchmaker_ban_end")]
    public string? MatchmakerBanEnd { get; set; }

    [JsonPropertyName("graveyard_permanent")]
    public bool? GraveyardPermanent { get; set; }

    [JsonPropertyName("graveyard_leave")]
    public string? GraveyardLeaveTime { get; set; }

    [JsonPropertyName("friends")]
    public List<uint> Friends { get; set; } = [];

    [JsonPropertyName("friend_requests_for")]
    public List<uint> FriendRequestsFor { get; set; } = [];

    [JsonPropertyName("friend_requests_from")]
    public List<uint> FriendRequestsFrom { get; set; } = [];

    public static string MakeId(ulong steamId) => $"player:{steamId}";
}

public class LeagueDocument
{
    [JsonPropertyName("tier")]
    public int Tier { get; set; }

    [JsonPropertyName("division")]
    public int Division { get; set; }

    [JsonPropertyName("points")]
    public int Points { get; set; }

    [JsonPropertyName("joined_time")]
    public string JoinedTime { get; set; } = string.Empty;

    [JsonPropertyName("last_played_time")]
    public string LastPlayedTime { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public int? Status { get; set; }
}

public class XpInfoDocument
{
    [JsonPropertyName("level")]
    public int Level { get; set; }

    [JsonPropertyName("level_xp")]
    public float LevelXp { get; set; }

    [JsonPropertyName("xp_for_next_level")]
    public float XpForNextLevel { get; set; }
}

public class ProgressionDocument
{
    [JsonPropertyName("player_progress")]
    public XpInfoDocument? PlayerProgress { get; set; }

    [JsonPropertyName("heroes_progress")]
    public Dictionary<string, XpInfoDocument>? HeroesProgress { get; set; }
}

public class LoadoutDocument
{
    [JsonPropertyName("hero_key")]
    public string HeroKey { get; set; } = string.Empty;

    [JsonPropertyName("skin_key")]
    public string SkinKey { get; set; } = string.Empty;

    [JsonPropertyName("devices")]
    public Dictionary<int, string>? Devices { get; set; }

    [JsonPropertyName("perks")]
    public List<string>? Perks { get; set; }
}

public class HeroStatsDocument
{
    [JsonPropertyName("hero")]
    public string Hero { get; set; } = string.Empty;

    [JsonPropertyName("wins")]
    public int Wins { get; set; }

    [JsonPropertyName("total_matches")]
    public int TotalMatches { get; set; }
}

public class MatchHistoryDocument
{
    [JsonPropertyName("match_id")]
    public string? MatchId { get; set; }

    [JsonPropertyName("hero_key")]
    public string HeroKey { get; set; } = string.Empty;

    [JsonPropertyName("skin_key")]
    public string SkinKey { get; set; } = string.Empty;

    [JsonPropertyName("map_key")]
    public string MapKey { get; set; } = string.Empty;

    [JsonPropertyName("game_mode_key")]
    public string GameModeKey { get; set; } = string.Empty;

    [JsonPropertyName("match_end_time")]
    public ulong MatchEndTime { get; set; }

    [JsonPropertyName("match_seconds")]
    public float MatchSeconds { get; set; }

    [JsonPropertyName("is_winner")]
    public bool IsWinner { get; set; }

    [JsonPropertyName("is_backfiller")]
    public bool IsBackfiller { get; set; }

    [JsonPropertyName("is_quit")]
    public bool IsQuit { get; set; }

    [JsonPropertyName("resources_earned")]
    public int ResourcesEarned { get; set; }

    [JsonPropertyName("blocks_built")]
    public int BlocksBuilt { get; set; }

    [JsonPropertyName("block_assist")]
    public int BlockAssist { get; set; }

    [JsonPropertyName("destruction")]
    public int Destruction { get; set; }

    [JsonPropertyName("objective_damage")]
    public int ObjectiveDamage { get; set; }

    [JsonPropertyName("kill")]
    public int Kill { get; set; }

    [JsonPropertyName("death")]
    public int Death { get; set; }

    [JsonPropertyName("assist")]
    public int Assist { get; set; }
}

public class TimeTrialDocument
{
    [JsonPropertyName("completed_goals")]
    public Dictionary<string, List<int>>? CompletedGoals { get; set; }

    [JsonPropertyName("best_result_time")]
    public Dictionary<string, float>? BestResultTime { get; set; }

    [JsonPropertyName("reset_time")]
    public ulong ResetTime { get; set; }
}
