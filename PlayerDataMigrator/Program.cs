using System.Text.Json.Serialization;
using CouchDB.Driver;
using CouchDB.Driver.Types;
using Moserware.Skills;
using SQLite;

// ---------------------------------------------------------------------------
// BNL Reloaded — Player Data Migration Tool
// Reads all rows from the legacy SQLite playerData.db and writes each player
// as a PlayerDocument into CouchDB.
//
// Usage:
//   dotnet run --project PlayerDataMigrator -- <db-path> <couch-host> <couch-user> <couch-password>
//
// Example:
//   dotnet run --project PlayerDataMigrator -- ../PlayerData/playerData.db http://localhost:5984 myuser mypassword
// ---------------------------------------------------------------------------

if (args.Length < 4)
{
    Console.WriteLine("Usage: PlayerDataMigrator <db-path> <couch-host> <couch-user> <couch-password>");
    return 1;
}

var dbPath    = args[0];
var couchHost = args[1];
var couchUser = args[2];
var couchPass = args[3];

if (!File.Exists(dbPath))
{
    Console.WriteLine($"SQLite database not found: {dbPath}");
    return 1;
}

// --- Read all rows from SQLite ---
Console.WriteLine($"Opening SQLite database: {dbPath}");
var sqlite = new SQLiteAsyncConnection(dbPath);
var records = await sqlite.Table<PlayerRecord>().ToListAsync();
Console.WriteLine($"Found {records.Count} player records.");

// --- Connect to CouchDB ---
Console.WriteLine($"Connecting to CouchDB at {couchHost}...");
using var couch = new CouchClient(couchHost, b => b.UseBasicAuthentication(couchUser, couchPass));
var db = await couch.GetOrCreateDatabaseAsync<PlayerDocument>("bnl_players");

// --- Convert and insert ---
int success = 0, skipped = 0, failed = 0;
foreach (var record in records)
{
    try
    {
        var player = PlayerData.FromPlayerRecord(record);
        var doc = player.ToPlayerDocument();

        // Check if already exists (idempotent re-run)
        var existing = await db.FindAsync(d => d.Id == doc.Id);
        if (existing.Count > 0)
        {
            Console.WriteLine($"  SKIP  [{record.PlayerId}] {record.Username} — already in CouchDB");
            skipped++;
            continue;
        }

        await db.AddAsync(doc);
        Console.WriteLine($"  OK    [{record.PlayerId}] {record.Username}");
        success++;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  FAIL  [{record.PlayerId}] {record.Username} — {ex.Message}");
        failed++;
    }
}

Console.WriteLine();
Console.WriteLine($"Migration complete: {success} inserted, {skipped} skipped, {failed} failed.");
return failed > 0 ? 1 : 0;

// ---------------------------------------------------------------------------
// Recovered SQLite model (from git history — PlayerRecord.cs was removed in
// the CouchDB migration commit).
// ---------------------------------------------------------------------------

[Table("Users")]
public class PlayerRecord
{
    [PrimaryKey, AutoIncrement]
    [Column("id")]
    public uint PlayerId { get; set; }

    [Column("steam_id")]
    public ulong SteamId { get; set; }

    [Column("username")]
    public string Username { get; set; } = string.Empty;

    [Column("role")]
    public PlayerRole PlayerRole { get; set; } = PlayerRole.User;

    [Column("region")]
    public string? Region { get; set; }

    [Column("rating_mean")]
    public double RatingMean { get; set; } = 25;

    [Column("rating_dev")]
    public double RatingDeviation { get; set; } = 25.0 / 3.0;

    [Column("rating_volatility")]
    public double RatingVolatility { get; set; } = 0.06;

    [Column("league_info")]
    public byte[]? LeagueInfo { get; set; }

    [Column("progression")]
    public byte[] Progression { get; set; } = [];

    [Column("looking_for_friends")]
    public bool LookingForFriends { get; set; }

    [Column("badge_info")]
    public byte[] BadgeInfo { get; set; } = [];

    [Column("last_played_hero")]
    public string? LastPlayedHero { get; set; }

    [Column("loadout_data")]
    public byte[] LoadoutData { get; set; } = [];

    [Column("hero_stats")]
    public byte[] HeroStats { get; set; } = [0];

    [Column("match_history")]
    public byte[] MatchHistory { get; set; } = [0];

    [Column("tutorial_tokens")]
    public int TutorialTokens { get; set; }

    [Column("time_trial_info")]
    public byte[] TimeTrialInfo { get; set; } = [];

    [Column("matchmaker_ban_end")]
    public DateTimeOffset? MatchmakerBanEnd { get; set; }

    [Column("graveyard_perma")]
    public bool? GraveyardPermanent { get; set; }

    [Column("graveyard_leave")]
    public DateTimeOffset? GraveyardLeaveTime { get; set; }

    [Column("friends")]
    public byte[] Friends { get; set; } = [0];

    [Column("friend_requests_for")]
    public byte[] FriendRequestsFor { get; set; } = [0];

    [Column("friend_requests_from")]
    public byte[] FriendRequestsFrom { get; set; } = [0];
}

// ---------------------------------------------------------------------------
// Recovered blob deserialization (from git history — removed in migration).
// ---------------------------------------------------------------------------

public class PlayerData
{
    public uint PlayerId { get; set; }
    public ulong SteamId { get; set; }
    public string Nickname { get; set; } = string.Empty;
    public PlayerRole Role { get; set; } = PlayerRole.User;
    public string? Region { get; set; }
    public Rating Rating { get; set; } = new(25, 25.0 / 3.0);
    public League? League { get; set; }
    public PlayerProgression Progression { get; set; } = new();
    public List<uint> Friends { get; set; } = [];
    public List<uint> RequestsFromFriends { get; set; } = [];
    public List<uint> RequestsFromMe { get; set; } = [];
    public bool LookingForFriends { get; set; }
    public Dictionary<BadgeType, List<Key>> Badges { get; set; } = new();
    public Key? LastPlayedHero { get; set; }
    public Dictionary<Key, LobbyLoadout> HeroLoadouts { get; set; } = new();
    public List<HeroStats> HeroStats { get; set; } = [];
    public List<MatchHistoryRecord> MatchHistory { get; set; } = [];
    public int TutorialTokens { get; set; }
    public TimeTrialData TimeTrial { get; set; } = new();
    public ulong? MatchmakerBanEnd { get; set; }
    public bool? GraveyardPermanent { get; set; }
    public ulong? GraveyardLeaveTime { get; set; }

    public static PlayerData FromPlayerRecord(PlayerRecord r) => new()
    {
        PlayerId          = r.PlayerId,
        SteamId           = r.SteamId,
        Nickname          = r.Username,
        Role              = r.PlayerRole,
        Region            = r.Region,
        Rating            = new Rating(r.RatingMean, r.RatingDeviation),
        League            = r.LeagueInfo != null ? ReadLeague(r.LeagueInfo) : null,
        Progression       = ReadProgression(r.Progression),
        LookingForFriends = r.LookingForFriends,
        Badges            = ReadBadges(r.BadgeInfo),
        LastPlayedHero    = r.LastPlayedHero != null ? new Key(r.LastPlayedHero) : null,
        HeroLoadouts      = ReadLoadouts(r.LoadoutData),
        HeroStats         = ReadStats(r.HeroStats),
        MatchHistory      = ReadMatchHistory(r.MatchHistory),
        TutorialTokens    = r.TutorialTokens,
        TimeTrial         = ReadTimeTrial(r.TimeTrialInfo),
        MatchmakerBanEnd  = (ulong?)r.MatchmakerBanEnd?.ToUnixTimeMilliseconds(),
        GraveyardPermanent = r.GraveyardPermanent,
        GraveyardLeaveTime = (ulong?)r.GraveyardLeaveTime?.ToUnixTimeMilliseconds(),
        Friends              = ReadFriends(r.Friends),
        RequestsFromFriends  = ReadFriends(r.FriendRequestsFor),
        RequestsFromMe       = ReadFriends(r.FriendRequestsFrom),
    };

    public PlayerDocument ToPlayerDocument() => new()
    {
        Id               = $"player:{SteamId}",
        PlayerId         = PlayerId,
        SteamId          = SteamId,
        Username         = Nickname,
        PlayerRole       = Role,
        Region           = Region,
        RatingMean       = Rating.Mean,
        RatingDeviation  = Rating.StandardDeviation,
        RatingVolatility = 0.06,
        LeagueInfo       = League != null ? new LeagueDocument
        {
            Tier           = League.Tier,
            Division       = League.Division,
            Points         = League.Points,
            JoinedTime     = League.JoinedTime.ToString("O"),
            LastPlayedTime = League.LastPlayedTime.ToString("O"),
            Status         = League.Status
        } : null,
        Progression = new ProgressionDocument
        {
            PlayerProgress = Progression.PlayerProgress != null ? new XpInfoDocument
            {
                Level          = Progression.PlayerProgress.Level,
                LevelXp        = Progression.PlayerProgress.LevelXp,
                XpForNextLevel = Progression.PlayerProgress.XpForNextLevel
            } : null,
            HeroesProgress = Progression.HeroesProgress?.ToDictionary(
                kvp => kvp.Key.Hash.ToString(),
                kvp => new XpInfoDocument
                {
                    Level          = kvp.Value.Level,
                    LevelXp        = kvp.Value.LevelXp,
                    XpForNextLevel = kvp.Value.XpForNextLevel
                })
        },
        LookingForFriends = LookingForFriends,
        BadgeInfo = Badges.ToDictionary(
            kvp => ((byte)kvp.Key).ToString(),
            kvp => kvp.Value.Select(k => k.Hash.ToString()).ToList()),
        LastPlayedHero = LastPlayedHero?.Hash.ToString(),
        LoadoutData = HeroLoadouts.ToDictionary(
            kvp => kvp.Key.Hash.ToString(),
            kvp => new LoadoutDocument
            {
                HeroKey = kvp.Value.HeroKey.Hash.ToString(),
                SkinKey = kvp.Value.SkinKey.Hash.ToString(),
                Devices = kvp.Value.Devices?.ToDictionary(d => d.Key, d => d.Value.Hash.ToString()),
                Perks   = kvp.Value.Perks?.Select(p => p.Hash.ToString()).ToList()
            }),
        HeroStats = HeroStats.Select(s => new HeroStatsDocument
        {
            Hero         = s.Hero.Hash.ToString(),
            Wins         = s.Wins,
            TotalMatches = s.TotalMatches
        }).ToList(),
        MatchHistory = MatchHistory.Select(m => new MatchHistoryDocument
        {
            MatchId         = m.MatchId != null ? System.Text.Encoding.UTF8.GetString(m.MatchId) : null,
            HeroKey         = m.HeroKey.Hash.ToString(),
            SkinKey         = m.SkinKey.Hash.ToString(),
            MapKey          = m.MapKey.Hash.ToString(),
            GameModeKey     = m.GameModeKey.Hash.ToString(),
            MatchEndTime    = m.MatchEndTime,
            MatchSeconds    = m.MatchSeconds,
            IsWinner        = m.IsWinner,
            IsBackfiller    = m.IsBackfiller,
            IsQuit          = m.IsQuit,
            ResourcesEarned = m.ResourcesEarned,
            BlocksBuilt     = m.BlocksBuilt,
            BlockAssist     = m.BlockAssist,
            Destruction     = m.Destruction,
            ObjectiveDamage = m.ObjectiveDamage,
            Kill            = m.Kill,
            Death           = m.Death,
            Assist          = m.Assist
        }).ToList(),
        TutorialTokens = TutorialTokens,
        TimeTrialInfo  = new TimeTrialDocument
        {
            ResetTime      = TimeTrial.ResetTime,
            CompletedGoals = TimeTrial.CompletedGoals?.ToDictionary(kvp => kvp.Key.Hash.ToString(), kvp => kvp.Value),
            BestResultTime = TimeTrial.BestResultTime?.ToDictionary(kvp => kvp.Key.Hash.ToString(), kvp => kvp.Value)
        },
        MatchmakerBanEnd  = MatchmakerBanEnd.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds((long)MatchmakerBanEnd.Value).ToString("O") : null,
        GraveyardPermanent = GraveyardPermanent,
        GraveyardLeaveTime = GraveyardLeaveTime.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds((long)GraveyardLeaveTime.Value).ToString("O") : null,
        Friends             = Friends,
        FriendRequestsFor   = RequestsFromFriends,
        FriendRequestsFrom  = RequestsFromMe
    };

    // --- Binary blob deserializers (recovered from git history) ---

    private static League ReadLeague(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        return League.ReadRecord(r);
    }

    private static PlayerProgression ReadProgression(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        return PlayerProgression.ReadRecord(r);
    }

    private static Dictionary<BadgeType, List<Key>> ReadBadges(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        return r.ReadMap<BadgeType, List<Key>, Dictionary<BadgeType, List<Key>>>(
            r.ReadByteEnum<BadgeType>, () => r.ReadList<Key, List<Key>>(Key.ReadRecord));
    }

    private static Dictionary<Key, LobbyLoadout> ReadLoadouts(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        return r.ReadMap<Key, LobbyLoadout, Dictionary<Key, LobbyLoadout>>(Key.ReadRecord, LobbyLoadout.ReadRecord);
    }

    private static List<HeroStats> ReadStats(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        return r.ReadList<HeroStats, List<HeroStats>>(HeroStats.ReadRecord);
    }

    private static List<MatchHistoryRecord> ReadMatchHistory(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        return r.ReadList<MatchHistoryRecord, List<MatchHistoryRecord>>(MatchHistoryRecord.ReadRecord);
    }

    private static TimeTrialData ReadTimeTrial(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        return TimeTrialData.ReadRecord(r);
    }

    private static List<uint> ReadFriends(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        return r.ReadList<uint, List<uint>>(r.ReadUInt32);
    }
}

// ---------------------------------------------------------------------------
// CouchDB document model (mirrors BNLReloadedServer/Database/PlayerDocument.cs)
// ---------------------------------------------------------------------------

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
}

public class LeagueDocument
{
    [JsonPropertyName("tier")]      public int Tier { get; set; }
    [JsonPropertyName("division")]  public int Division { get; set; }
    [JsonPropertyName("points")]    public int Points { get; set; }
    [JsonPropertyName("joined_time")]      public string JoinedTime { get; set; } = string.Empty;
    [JsonPropertyName("last_played_time")] public string LastPlayedTime { get; set; } = string.Empty;
    [JsonPropertyName("status")]    public int? Status { get; set; }
}

public class XpInfoDocument
{
    [JsonPropertyName("level")]            public int Level { get; set; }
    [JsonPropertyName("level_xp")]         public float LevelXp { get; set; }
    [JsonPropertyName("xp_for_next_level")] public float XpForNextLevel { get; set; }
}

public class ProgressionDocument
{
    [JsonPropertyName("player_progress")]  public XpInfoDocument? PlayerProgress { get; set; }
    [JsonPropertyName("heroes_progress")]  public Dictionary<string, XpInfoDocument>? HeroesProgress { get; set; }
}

public class LoadoutDocument
{
    [JsonPropertyName("hero_key")]  public string HeroKey { get; set; } = string.Empty;
    [JsonPropertyName("skin_key")]  public string SkinKey { get; set; } = string.Empty;
    [JsonPropertyName("devices")]   public Dictionary<int, string>? Devices { get; set; }
    [JsonPropertyName("perks")]     public List<string>? Perks { get; set; }
}

public class HeroStatsDocument
{
    [JsonPropertyName("hero")]          public string Hero { get; set; } = string.Empty;
    [JsonPropertyName("wins")]          public int Wins { get; set; }
    [JsonPropertyName("total_matches")] public int TotalMatches { get; set; }
}

public class MatchHistoryDocument
{
    [JsonPropertyName("match_id")]        public string? MatchId { get; set; }
    [JsonPropertyName("hero_key")]        public string HeroKey { get; set; } = string.Empty;
    [JsonPropertyName("skin_key")]        public string SkinKey { get; set; } = string.Empty;
    [JsonPropertyName("map_key")]         public string MapKey { get; set; } = string.Empty;
    [JsonPropertyName("game_mode_key")]   public string GameModeKey { get; set; } = string.Empty;
    [JsonPropertyName("match_end_time")]  public ulong MatchEndTime { get; set; }
    [JsonPropertyName("match_seconds")]   public float MatchSeconds { get; set; }
    [JsonPropertyName("is_winner")]       public bool IsWinner { get; set; }
    [JsonPropertyName("is_backfiller")]   public bool IsBackfiller { get; set; }
    [JsonPropertyName("is_quit")]         public bool IsQuit { get; set; }
    [JsonPropertyName("resources_earned")] public int ResourcesEarned { get; set; }
    [JsonPropertyName("blocks_built")]    public int BlocksBuilt { get; set; }
    [JsonPropertyName("block_assist")]    public int BlockAssist { get; set; }
    [JsonPropertyName("destruction")]     public int Destruction { get; set; }
    [JsonPropertyName("objective_damage")] public int ObjectiveDamage { get; set; }
    [JsonPropertyName("kill")]            public int Kill { get; set; }
    [JsonPropertyName("death")]           public int Death { get; set; }
    [JsonPropertyName("assist")]          public int Assist { get; set; }
}

public class TimeTrialDocument
{
    [JsonPropertyName("completed_goals")]  public Dictionary<string, List<int>>? CompletedGoals { get; set; }
    [JsonPropertyName("best_result_time")] public Dictionary<string, float>? BestResultTime { get; set; }
    [JsonPropertyName("reset_time")]       public ulong ResetTime { get; set; }
}
