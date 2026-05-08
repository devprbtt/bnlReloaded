using System.Text;
using BNLReloadedServer.BaseTypes;
using BNLReloadedServer.ProtocolHelpers;
using Moserware.Skills;

namespace BNLReloadedServer.Database;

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
    public Dictionary<int, Notification> Notifications { get; set; } = new();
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

    // Network protocol serialization — unchanged, used to send player data to clients.
    public void Write(BinaryWriter writer)
    {
        new BitField(true, true, true, true, Region != null, true, League != null, true, true, true, true, true, true, true, LastPlayedHero.HasValue, true, true, true,
            true, true, MatchmakerBanEnd.HasValue, GraveyardPermanent.HasValue, GraveyardLeaveTime.HasValue).Write(writer);
        writer.Write(PlayerId);
        writer.Write(SteamId);
        writer.Write(Nickname);
        writer.WriteByteEnum(Role);
        if (Region != null)
        {
            writer.Write(Region);
        }
        writer.Write(Rating);
        if (League != null)
        {
            League.WriteRecord(writer, League);
        }
        PlayerProgression.WriteRecord(writer, Progression);
        writer.WriteList(Friends, writer.Write);
        writer.WriteList(RequestsFromFriends, writer.Write);
        writer.WriteList(RequestsFromMe, writer.Write);
        writer.Write(LookingForFriends);
        writer.WriteMap(Notifications, writer.Write, Notification.WriteVariant);
        writer.WriteMap(Badges, writer.WriteByteEnum, list => writer.WriteList(list, Key.WriteRecord));
        if (LastPlayedHero.HasValue)
        {
            Key.WriteRecord(writer, LastPlayedHero.Value);
        }
        writer.WriteMap(HeroLoadouts, Key.WriteRecord, LobbyLoadout.WriteRecord);
        writer.WriteList(HeroStats, BaseTypes.HeroStats.WriteRecord);
        writer.WriteList(MatchHistory, MatchHistoryRecord.WriteRecord);
        writer.Write(TutorialTokens);
        TimeTrialData.WriteRecord(writer, TimeTrial);
        if (MatchmakerBanEnd.HasValue)
        {
            writer.Write(MatchmakerBanEnd.Value);
        }

        if (GraveyardPermanent.HasValue)
        {
            writer.Write(GraveyardPermanent.Value);
        }

        if (GraveyardLeaveTime.HasValue)
        {
            writer.Write(GraveyardLeaveTime.Value);
        }
    }

    public void Read(BinaryReader reader)
    {
        var bitField = new BitField(23);
        bitField.Read(reader);
        if (bitField[0])
        {
            PlayerId = reader.ReadUInt32();
        }

        if (bitField[1])
        {
            SteamId = reader.ReadUInt64();
        }

        if (bitField[2])
        {
            Nickname = reader.ReadString();
        }

        if (bitField[3])
        {
            Role = reader.ReadByteEnum<PlayerRole>();
        }

        Region = bitField[4] ? reader.ReadString() : null;

        if (bitField[5])
        {
            Rating = reader.ReadRating();
        }

        League = bitField[6] ? League.ReadRecord(reader) : null;

        if (bitField[7])
        {
            Progression = PlayerProgression.ReadRecord(reader);
        }

        if (bitField[8])
        {
            Friends = reader.ReadList<uint, List<uint>>(reader.ReadUInt32);
        }

        if (bitField[9])
        {
            RequestsFromFriends = reader.ReadList<uint, List<uint>>(reader.ReadUInt32);
        }

        if (bitField[10])
        {
            RequestsFromMe = reader.ReadList<uint, List<uint>>(reader.ReadUInt32);
        }

        if (bitField[11])
        {
            LookingForFriends = reader.ReadBoolean();
        }

        if (bitField[12])
        {
            Notifications =
                reader.ReadMap<int, Notification, Dictionary<int, Notification>>(reader.ReadInt32,
                    Notification.ReadVariant);
        }

        if (bitField[13])
        {
            Badges = reader.ReadMap<BadgeType, List<Key>, Dictionary<BadgeType, List<Key>>>(
                reader.ReadByteEnum<BadgeType>, () => reader.ReadList<Key, List<Key>>(Key.ReadRecord));
        }

        LastPlayedHero = bitField[14] ? Key.ReadRecord(reader) : null;

        if (bitField[15])
        {
            HeroLoadouts = reader.ReadMap<Key, LobbyLoadout, Dictionary<Key, LobbyLoadout>>(Key.ReadRecord, LobbyLoadout.ReadRecord);
        }

        if (bitField[16])
        {
            HeroStats = reader.ReadList<HeroStats, List<HeroStats>>(BaseTypes.HeroStats.ReadRecord);
        }

        if (bitField[17])
        {
            MatchHistory = reader.ReadList<MatchHistoryRecord, List<MatchHistoryRecord>>(MatchHistoryRecord.ReadRecord);
        }

        if (bitField[18])
        {
            TutorialTokens = reader.ReadInt32();
        }

        if (bitField[19])
        {
            TimeTrial = TimeTrialData.ReadRecord(reader);
        }

        MatchmakerBanEnd = bitField[20] ? reader.ReadUInt64() : null;
        GraveyardPermanent = bitField[21] ? reader.ReadBoolean() : null;
        GraveyardLeaveTime = bitField[22] ? reader.ReadUInt64() : null;
    }

    public static void WriteRecord(BinaryWriter writer, PlayerData value) => value.Write(writer);

    public static PlayerData ReadRecord(BinaryReader reader)
    {
        var playerData = new PlayerData();
        playerData.Read(reader);
        return playerData;
    }

    // CouchDB document conversion — replaces ToPlayerRecord / FromPlayerRecord.

    public PlayerDocument ToPlayerDocument() =>
        new()
        {
            Id = PlayerDocument.MakeId(SteamId),
            PlayerId = PlayerId,
            SteamId = SteamId,
            Username = Nickname,
            PlayerRole = Role,
            Region = Region,
            RatingMean = Rating.Mean,
            RatingDeviation = Rating.StandardDeviation,
            LeagueInfo = League != null ? new LeagueDocument
            {
                Tier = League.Tier,
                Division = League.Division,
                Points = League.Points,
                JoinedTime = League.JoinedTime.ToString("O"),
                LastPlayedTime = League.LastPlayedTime.ToString("O"),
                Status = League.Status
            } : null,
            Progression = new ProgressionDocument
            {
                PlayerProgress = Progression.PlayerProgress != null ? new XpInfoDocument
                {
                    Level = Progression.PlayerProgress.Level,
                    LevelXp = Progression.PlayerProgress.LevelXp,
                    XpForNextLevel = Progression.PlayerProgress.XpForNextLevel
                } : null,
                HeroesProgress = Progression.HeroesProgress?.ToDictionary(
                    kvp => kvp.Key.Hash.ToString(),
                    kvp => new XpInfoDocument
                    {
                        Level = kvp.Value.Level,
                        LevelXp = kvp.Value.LevelXp,
                        XpForNextLevel = kvp.Value.XpForNextLevel
                    })
            },
            LookingForFriends = LookingForFriends,
            BadgeInfo = Badges.ToDictionary(
                kvp => ((byte)kvp.Key).ToString(),
                kvp => kvp.Value.Select(k => k.Hash.ToString()).ToList()),
            LastPlayedHero = LastPlayedHero.HasValue ? LastPlayedHero.Value.Hash.ToString() : null,
            LoadoutData = HeroLoadouts.ToDictionary(
                kvp => kvp.Key.Hash.ToString(),
                kvp => new LoadoutDocument
                {
                    HeroKey = kvp.Value.HeroKey.Hash.ToString(),
                    SkinKey = kvp.Value.SkinKey.Hash.ToString(),
                    Devices = kvp.Value.Devices?.ToDictionary(d => d.Key, d => d.Value.Hash.ToString()),
                    Perks = kvp.Value.Perks?.Select(p => p.Hash.ToString()).ToList()
                }),
            HeroStats = HeroStats.Select(s => new HeroStatsDocument
            {
                Hero = s.Hero.Hash.ToString(),
                Wins = s.Wins,
                TotalMatches = s.TotalMatches
            }).ToList(),
            MatchHistory = MatchHistory.Select(m => new MatchHistoryDocument
            {
                MatchId = m.MatchId != null ? Encoding.UTF8.GetString(m.MatchId) : null,
                HeroKey = m.HeroKey.Hash.ToString(),
                SkinKey = m.SkinKey.Hash.ToString(),
                MapKey = m.MapKey.Hash.ToString(),
                GameModeKey = m.GameModeKey.Hash.ToString(),
                MatchEndTime = m.MatchEndTime,
                MatchSeconds = m.MatchSeconds,
                IsWinner = m.IsWinner,
                IsBackfiller = m.IsBackfiller,
                IsQuit = m.IsQuit,
                ResourcesEarned = m.ResourcesEarned,
                BlocksBuilt = m.BlocksBuilt,
                BlockAssist = m.BlockAssist,
                Destruction = m.Destruction,
                ObjectiveDamage = m.ObjectiveDamage,
                Kill = m.Kill,
                Death = m.Death,
                Assist = m.Assist
            }).ToList(),
            TutorialTokens = TutorialTokens,
            TimeTrialInfo = new TimeTrialDocument
            {
                ResetTime = TimeTrial.ResetTime,
                CompletedGoals = TimeTrial.CompletedGoals?.ToDictionary(
                    kvp => kvp.Key.Hash.ToString(),
                    kvp => kvp.Value),
                BestResultTime = TimeTrial.BestResultTime?.ToDictionary(
                    kvp => kvp.Key.Hash.ToString(),
                    kvp => kvp.Value)
            },
            MatchmakerBanEnd = MatchmakerBanEnd.HasValue
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)MatchmakerBanEnd.Value).ToString("O")
                : null,
            GraveyardPermanent = GraveyardPermanent,
            GraveyardLeaveTime = GraveyardLeaveTime.HasValue
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)GraveyardLeaveTime.Value).ToString("O")
                : null,
            Friends = Friends,
            FriendRequestsFor = RequestsFromFriends,
            FriendRequestsFrom = RequestsFromMe
        };

    public static PlayerData FromPlayerDocument(PlayerDocument doc) =>
        new()
        {
            PlayerId = doc.PlayerId,
            SteamId = doc.SteamId,
            Nickname = doc.Username,
            Role = doc.PlayerRole,
            Region = doc.Region,
            Rating = new Rating(doc.RatingMean, doc.RatingDeviation),
            League = doc.LeagueInfo != null ? new League
            {
                Tier = doc.LeagueInfo.Tier,
                Division = doc.LeagueInfo.Division,
                Points = doc.LeagueInfo.Points,
                JoinedTime = DateTime.Parse(doc.LeagueInfo.JoinedTime),
                LastPlayedTime = DateTime.Parse(doc.LeagueInfo.LastPlayedTime),
                Status = doc.LeagueInfo.Status
            } : null,
            Progression = new PlayerProgression
            {
                PlayerProgress = doc.Progression.PlayerProgress != null ? new XpInfo
                {
                    Level = doc.Progression.PlayerProgress.Level,
                    LevelXp = doc.Progression.PlayerProgress.LevelXp,
                    XpForNextLevel = doc.Progression.PlayerProgress.XpForNextLevel
                } : null,
                HeroesProgress = doc.Progression.HeroesProgress?.ToDictionary(
                    kvp => Key.FromHash(uint.Parse(kvp.Key)),
                    kvp => new XpInfo
                    {
                        Level = kvp.Value.Level,
                        LevelXp = kvp.Value.LevelXp,
                        XpForNextLevel = kvp.Value.XpForNextLevel
                    })
            },
            LookingForFriends = doc.LookingForFriends,
            Badges = doc.BadgeInfo.ToDictionary(
                kvp => (BadgeType)byte.Parse(kvp.Key),
                kvp => kvp.Value.Select(h => Key.FromHash(uint.Parse(h))).ToList()),
            LastPlayedHero = doc.LastPlayedHero != null
                ? Key.FromHash(uint.Parse(doc.LastPlayedHero))
                : null,
            HeroLoadouts = doc.LoadoutData.ToDictionary(
                kvp => Key.FromHash(uint.Parse(kvp.Key)),
                kvp => new LobbyLoadout
                {
                    HeroKey = Key.FromHash(uint.Parse(kvp.Value.HeroKey)),
                    SkinKey = Key.FromHash(uint.Parse(kvp.Value.SkinKey)),
                    Devices = kvp.Value.Devices?.ToDictionary(d => d.Key, d => Key.FromHash(uint.Parse(d.Value))),
                    Perks = kvp.Value.Perks?.Select(p => Key.FromHash(uint.Parse(p))).ToList()
                }),
            HeroStats = doc.HeroStats.Select(s => new HeroStats
            {
                Hero = Key.FromHash(uint.Parse(s.Hero)),
                Wins = s.Wins,
                TotalMatches = s.TotalMatches
            }).ToList(),
            MatchHistory = doc.MatchHistory.Select(m => new MatchHistoryRecord
            {
                MatchId = m.MatchId != null ? Encoding.UTF8.GetBytes(m.MatchId) : null,
                HeroKey = Key.FromHash(uint.Parse(m.HeroKey)),
                SkinKey = Key.FromHash(uint.Parse(m.SkinKey)),
                MapKey = Key.FromHash(uint.Parse(m.MapKey)),
                GameModeKey = Key.FromHash(uint.Parse(m.GameModeKey)),
                MatchEndTime = m.MatchEndTime,
                MatchSeconds = m.MatchSeconds,
                IsWinner = m.IsWinner,
                IsBackfiller = m.IsBackfiller,
                IsQuit = m.IsQuit,
                ResourcesEarned = m.ResourcesEarned,
                BlocksBuilt = m.BlocksBuilt,
                BlockAssist = m.BlockAssist,
                Destruction = m.Destruction,
                ObjectiveDamage = m.ObjectiveDamage,
                Kill = m.Kill,
                Death = m.Death,
                Assist = m.Assist
            }).ToList(),
            TutorialTokens = doc.TutorialTokens,
            TimeTrial = new TimeTrialData
            {
                ResetTime = doc.TimeTrialInfo.ResetTime,
                CompletedGoals = doc.TimeTrialInfo.CompletedGoals?.ToDictionary(
                    kvp => Key.FromHash(uint.Parse(kvp.Key)),
                    kvp => kvp.Value),
                BestResultTime = doc.TimeTrialInfo.BestResultTime?.ToDictionary(
                    kvp => Key.FromHash(uint.Parse(kvp.Key)),
                    kvp => kvp.Value)
            },
            MatchmakerBanEnd = doc.MatchmakerBanEnd != null
                ? (ulong)DateTimeOffset.Parse(doc.MatchmakerBanEnd).ToUnixTimeMilliseconds()
                : null,
            GraveyardPermanent = doc.GraveyardPermanent,
            GraveyardLeaveTime = doc.GraveyardLeaveTime != null
                ? (ulong)DateTimeOffset.Parse(doc.GraveyardLeaveTime).ToUnixTimeMilliseconds()
                : null,
            Friends = doc.Friends,
            RequestsFromFriends = doc.FriendRequestsFor,
            RequestsFromMe = doc.FriendRequestsFrom
        };
}
