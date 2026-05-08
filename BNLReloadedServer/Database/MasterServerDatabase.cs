using System.Collections.Concurrent;
using System.Text;
using BNLReloadedServer.BaseTypes;
using BNLReloadedServer.Service;
using CouchDB.Driver;
using CouchDB.Driver.Query.Extensions;
using Moserware.Skills;

namespace BNLReloadedServer.Database;

public class MasterServerDatabase : IMasterServerDatabase
{
    private readonly List<RegionInfo> _regionServers = [];
    private readonly ConcurrentDictionary<string, IServiceMasterServer> _regionServerConnections = new();
    private readonly CouchDatabase<PlayerDocument> _playerDb;

    private readonly SemaphoreSlim _asyncLock = new(1, 1);

    public MasterServerDatabase(CouchClient couchClient)
    {
        _playerDb = couchClient.GetOrCreateDatabaseAsync<PlayerDocument>("bnl_players").GetAwaiter().GetResult();
        EnsureIndexesAsync().GetAwaiter().GetResult();
    }

    private async Task EnsureIndexesAsync()
    {
        await _playerDb.CreateIndexAsync("idx_steam_id", b => b.IndexByFields(f => f.SteamId));
        await _playerDb.CreateIndexAsync("idx_player_id", b => b.IndexByFields(f => f.PlayerId));
        await _playerDb.CreateIndexAsync("idx_username", b => b.IndexByFields(f => f.Username));
        await _playerDb.CreateIndexAsync("idx_rating_mean", b => b.IndexByFields(f => f.RatingMean));
    }

    public List<RegionInfo> GetRegionServers() => _regionServers;

    public bool AddRegionServer(string id, string host, RegionGuiInfo regionGuiInfo, IServiceMasterServer? serviceMasterServer = null)
    {
        if (_regionServers.Any(x => x.Id == id)) return false;
        _regionServers.Add(new RegionInfo
        {
            Id = id,
            Host = host,
            Info = regionGuiInfo,
            Port = 28101
        });

        if (serviceMasterServer != null)
            _regionServerConnections[id] = serviceMasterServer;

        return true;
    }

    public bool RemoveRegionServer(string id)
    {
        if (_regionServerConnections.Remove(id, out _))
        {
            return _regionServers.RemoveAll(r => r.Id == id) > 0;
        }

        return false;
    }

    public RegionInfo? GetRegionServer(string id) => _regionServers.FirstOrDefault(x => x.Id == id);

    public async Task<PlayerData> AddPlayer(ulong steamId, string playerName, string region)
    {
        var docId = PlayerDocument.MakeId(steamId);
        var existing = await _playerDb.FindAsync(s => s.Id == docId);
        if (existing.Count > 0)
        {
            return PlayerData.FromPlayerDocument(existing[0]);
        }

        // Determine next player ID — query max existing or use document count
        var allIds = await _playerDb.FindAsync(s => s.Type == "player", s => s.PlayerId);
        uint nextId = allIds.Count > 0 ? allIds.Max(d => d.PlayerId) + 1 : 1;

        var newDoc = new PlayerDocument
        {
            Id = docId,
            PlayerId = nextId,
            SteamId = steamId,
            Username = playerName,
            PlayerRole = PlayerRole.User,
            Region = region,
            Progression = new ProgressionDocument
            {
                PlayerProgress = null,
                HeroesProgress = null
            }
        };

        await _playerDb.AddAsync(newDoc);
        return PlayerData.FromPlayerDocument(newDoc);
    }

    public async Task<PlayerData?> GetPlayer(ulong steamId)
    {
        var results = await _playerDb.FindAsync(s => s.SteamId == steamId);
        var doc = results.FirstOrDefault();
        return doc != null ? PlayerData.FromPlayerDocument(doc) : null;
    }

    public async Task<PlayerData?> GetPlayer(uint playerId)
    {
        var results = await _playerDb.FindAsync(s => s.PlayerId == playerId);
        var doc = results.FirstOrDefault();
        return doc != null ? PlayerData.FromPlayerDocument(doc) : null;
    }

    public async Task<bool> SetRegionForPlayer(uint playerId, string region)
    {
        await _asyncLock.WaitAsync();
        try
        {
            var doc = (await _playerDb.FindAsync(s => s.PlayerId == playerId)).FirstOrDefault();
            if (doc == null) return false;
            doc.Region = region;
            await _playerDb.AddOrUpdateAsync(doc);
        }
        finally
        {
            _asyncLock.Release();
        }
        return true;
    }

    public async Task<bool> SetUsernameForPlayer(uint playerId, string username)
    {
        await _asyncLock.WaitAsync();
        try
        {
            var doc = (await _playerDb.FindAsync(s => s.PlayerId == playerId)).FirstOrDefault();
            if (doc == null) return false;
            doc.Username = username;
            await _playerDb.AddOrUpdateAsync(doc);
            foreach (var regionServer in _regionServerConnections.Values)
            {
                regionServer.SendPlayerUpdate(playerId, new PlayerUpdate { Nickname = username });
            }
        }
        finally
        {
            _asyncLock.Release();
        }
        return true;
    }

    public async Task<bool> SetLookingForFriendsForPlayer(uint playerId, bool lookingForFriends)
    {
        await _asyncLock.WaitAsync();
        try
        {
            var doc = (await _playerDb.FindAsync(s => s.PlayerId == playerId)).FirstOrDefault();
            if (doc == null) return false;
            doc.LookingForFriends = lookingForFriends;
            await _playerDb.AddOrUpdateAsync(doc);
            foreach (var regionServer in _regionServerConnections.Values)
            {
                regionServer.SendPlayerUpdate(playerId, new PlayerUpdate { LookingForFriends = lookingForFriends });
            }
        }
        finally
        {
            _asyncLock.Release();
        }
        return true;
    }

    public async Task<bool> SetLastPlayedForPlayer(uint playerId, Key hero)
    {
        await _asyncLock.WaitAsync();
        try
        {
            var doc = (await _playerDb.FindAsync(s => s.PlayerId == playerId)).FirstOrDefault();
            if (doc == null) return false;
            doc.LastPlayedHero = hero.GetCard<CardUnit>()?.Id;
            await _playerDb.AddOrUpdateAsync(doc);
            foreach (var regionServer in _regionServerConnections.Values)
            {
                regionServer.SendPlayerUpdate(playerId, new PlayerUpdate { LastPlayedHero = hero });
            }
        }
        finally
        {
            _asyncLock.Release();
        }
        return true;
    }

    public async Task<bool> SetBadgesForPlayer(uint playerId, Dictionary<BadgeType, List<Key>> badges)
    {
        await _asyncLock.WaitAsync();
        try
        {
            var doc = (await _playerDb.FindAsync(s => s.PlayerId == playerId)).FirstOrDefault();
            if (doc == null) return false;
            doc.BadgeInfo = badges.ToDictionary(
                kvp => ((byte)kvp.Key).ToString(),
                kvp => kvp.Value.Select(k => k.Hash.ToString()).ToList());
            await _playerDb.AddOrUpdateAsync(doc);
            foreach (var regionServer in _regionServerConnections.Values)
            {
                regionServer.SendPlayerUpdate(playerId, new PlayerUpdate { SelectedBadges = badges });
            }
        }
        finally
        {
            _asyncLock.Release();
        }
        return true;
    }

    public async Task<bool> SetLoadoutForPlayer(uint playerId, Key hero, LobbyLoadout loadout)
    {
        await _asyncLock.WaitAsync();
        try
        {
            var doc = (await _playerDb.FindAsync(s => s.PlayerId == playerId)).FirstOrDefault();
            if (doc == null) return false;

            var pData = PlayerData.FromPlayerDocument(doc);
            pData.HeroLoadouts[hero] = loadout;
            var updatedDoc = pData.ToPlayerDocument();
            updatedDoc.Rev = doc.Rev;
            await _playerDb.AddOrUpdateAsync(updatedDoc);
            foreach (var regionServer in _regionServerConnections.Values)
            {
                regionServer.SendLobbyLoadout(playerId, pData.HeroLoadouts);
            }
        }
        finally
        {
            _asyncLock.Release();
        }
        return true;
    }

    public async Task<bool> SetNewMatchDataForPlayer(EndMatchResults endMatchResults)
    {
        await _asyncLock.WaitAsync();
        try
        {
            var doc = (await _playerDb.FindAsync(s => s.PlayerId == endMatchResults.PlayerId)).FirstOrDefault();
            if (doc == null) return false;

            var currPlayer = PlayerData.FromPlayerDocument(doc);
            var endMatchData = endMatchResults.MatchData;
            var hero = endMatchData.HeroKey;

            if (currPlayer.HeroStats.All(x => x.Hero != hero))
            {
                currPlayer.HeroStats.Add(new HeroStats { Hero = hero, TotalMatches = 0, Wins = 0 });
            }

            foreach (var stat in currPlayer.HeroStats.FindAll(s => s.Hero == hero))
            {
                if (endMatchData is not { IsBackfiller: false }) continue;
                stat.TotalMatches += 1;
                if (endMatchData is { IsWinner: true })
                    stat.Wins += 1;
            }

            if (endMatchData.OldPlayerXp is not null && endMatchData.RewardXp > 0)
            {
                currPlayer.Progression.PlayerProgress =
                    CatalogueHelper.LeveLUp(endMatchData.OldPlayerXp, endMatchData.RewardXp);
            }

            if (endMatchData.NewHeroXp is not null)
            {
                currPlayer.Progression.HeroesProgress?[hero] = endMatchData.NewHeroXp;
            }

            var encoder = new UTF8Encoding();
            var currPlayerResults =
                endMatchData.PlayersData?.FirstOrDefault(x => x.PlayerId == endMatchResults.PlayerId);
            var history = new MatchHistoryRecord
            {
                MatchId = encoder.GetBytes(endMatchResults.GameInstanceId),
                HeroKey = hero,
                SkinKey = endMatchData.SkinKey,
                MapKey = endMatchResults.MapKey,
                GameModeKey = endMatchResults.GameModeKey,
                MatchEndTime = endMatchResults.MatchEndTime,
                MatchSeconds = endMatchData.MatchSeconds,
                IsWinner = endMatchData.IsWinner,
                IsBackfiller = endMatchData.IsBackfiller,
                IsQuit = endMatchData.IsAfk,
                ResourcesEarned = currPlayerResults?.Stats?.Stats?.GetValueOrDefault(PlayerMatchStatType.Earned) ?? 0,
                BlocksBuilt = currPlayerResults?.Stats?.Stats?.GetValueOrDefault(PlayerMatchStatType.Built) ?? 0,
                BlockAssist = currPlayerResults?.Stats?.Stats?.GetValueOrDefault(PlayerMatchStatType.BlockAssist) ?? 0,
                Destruction = currPlayerResults?.Stats?.Stats?.GetValueOrDefault(PlayerMatchStatType.Destroyed) ?? 0,
                ObjectiveDamage = currPlayerResults?.Stats?.Stats?.GetValueOrDefault(PlayerMatchStatType.Objective) ?? 0,
                Kill = currPlayerResults?.Stats?.Stats?.GetValueOrDefault(PlayerMatchStatType.Kill) ?? 0,
                Death = currPlayerResults?.Stats?.Stats?.GetValueOrDefault(PlayerMatchStatType.Death) ?? 0,
                Assist = currPlayerResults?.Stats?.Stats?.GetValueOrDefault(PlayerMatchStatType.Assist) ?? 0
            };

            currPlayer.MatchHistory = currPlayer.MatchHistory.Prepend(history).Take(10).ToList();

            var updatedDoc = currPlayer.ToPlayerDocument();
            updatedDoc.Rev = doc.Rev;
            await _playerDb.AddOrUpdateAsync(updatedDoc);
            foreach (var regionServer in _regionServerConnections.Values)
            {
                regionServer.SendHeroStats(currPlayer.PlayerId, currPlayer.HeroStats);
                regionServer.SendPlayerUpdate(currPlayer.PlayerId, new PlayerUpdate { Progression = currPlayer.Progression });
                regionServer.SendMatchHistory(currPlayer.PlayerId, currPlayer.MatchHistory);
            }
        }
        finally
        {
            _asyncLock.Release();
        }
        return true;
    }

    public async Task<bool> SetNewRatings(List<uint> winners, List<uint> losers, HashSet<uint> excluded)
    {
        await _asyncLock.WaitAsync();
        try
        {
            if (winners.Count <= 2 && losers.Count <= 2)
                return true;

            var winnerDocs = await _playerDb.FindAsync(s => winners.Contains(s.PlayerId));
            var loserDocs = await _playerDb.FindAsync(s => losers.Contains(s.PlayerId));

            var winnerPlayers = winnerDocs.Select(PlayerData.FromPlayerDocument).ToList();
            var loserPlayers = loserDocs.Select(PlayerData.FromPlayerDocument).ToList();

            var winnerRatings = winnerPlayers.ToDictionary(k => new Player<uint>(k.PlayerId), v => v.Rating);
            var loserRatings = loserPlayers.ToDictionary(k => new Player<uint>(k.PlayerId), v => v.Rating);

            var newRatings =
                TrueSkillCalculator.CalculateNewRatings(Databases.DefaultGameInfo, [winnerRatings, loserRatings], 1, 2);

            var allPlayers = winnerPlayers.Union(loserPlayers).ToList();
            foreach (var (playerId, rating) in newRatings.ToDictionary(k => k.Key.Id, v => v.Value))
            {
                if (excluded.Contains(playerId)) continue;
                var player = allPlayers.FirstOrDefault(x => x.PlayerId == playerId);
                if (player != null) player.Rating = rating;
            }

            var allDocs = winnerDocs.Union(loserDocs).ToList();
            var updatedDocs = allPlayers.Select(p =>
            {
                var updated = p.ToPlayerDocument();
                var original = allDocs.FirstOrDefault(d => d.PlayerId == p.PlayerId);
                if (original != null) updated.Rev = original.Rev;
                return updated;
            }).ToList();

            await _playerDb.AddOrUpdateRangeAsync(updatedDocs);
            foreach (var regionServer in _regionServerConnections.Values)
            {
                regionServer.SendRatingsUpdate(allPlayers.ToDictionary(p => p.PlayerId, p => p.Rating));
            }
        }
        finally
        {
            _asyncLock.Release();
        }
        return true;
    }

    public async Task<bool> SetFriends(uint receiverId, uint senderId, bool accepted)
    {
        await _asyncLock.WaitAsync();
        try
        {
            var receiverDoc = (await _playerDb.FindAsync(s => s.PlayerId == receiverId)).FirstOrDefault();
            var senderDoc = (await _playerDb.FindAsync(s => s.PlayerId == senderId)).FirstOrDefault();
            if (receiverDoc == null || senderDoc == null) return false;

            var receiverPlayer = PlayerData.FromPlayerDocument(receiverDoc);
            var senderPlayer = PlayerData.FromPlayerDocument(senderDoc);

            receiverPlayer.RequestsFromFriends.Remove(senderId);
            senderPlayer.RequestsFromMe.Remove(receiverId);

            if (accepted)
            {
                if (!receiverPlayer.Friends.Contains(senderId)) receiverPlayer.Friends.Add(senderId);
                if (!senderPlayer.Friends.Contains(receiverId)) senderPlayer.Friends.Add(receiverId);
            }
            else
            {
                receiverPlayer.Friends.Remove(senderId);
                senderPlayer.Friends.Remove(receiverId);
            }

            var updatedReceiver = receiverPlayer.ToPlayerDocument();
            updatedReceiver.Rev = receiverDoc.Rev;
            var updatedSender = senderPlayer.ToPlayerDocument();
            updatedSender.Rev = senderDoc.Rev;

            await _playerDb.AddOrUpdateRangeAsync([updatedReceiver, updatedSender]);
            foreach (var regionServer in _regionServerConnections.Values)
            {
                regionServer.SendFriendUpdate(receiverId, receiverPlayer.Friends, receiverPlayer.RequestsFromFriends, null);
                regionServer.SendFriendUpdate(senderId, senderPlayer.Friends, null, senderPlayer.RequestsFromMe);
            }
        }
        finally
        {
            _asyncLock.Release();
        }
        return true;
    }

    public async Task<bool> SetFriendRequest(uint receiverId, uint senderId)
    {
        await _asyncLock.WaitAsync();
        try
        {
            var receiverDoc = (await _playerDb.FindAsync(s => s.PlayerId == receiverId)).FirstOrDefault();
            var senderDoc = (await _playerDb.FindAsync(s => s.PlayerId == senderId)).FirstOrDefault();
            if (receiverDoc == null || senderDoc == null) return false;

            var receiverPlayer = PlayerData.FromPlayerDocument(receiverDoc);
            var senderPlayer = PlayerData.FromPlayerDocument(senderDoc);

            if (!receiverPlayer.RequestsFromFriends.Contains(senderId))
                receiverPlayer.RequestsFromFriends.Add(senderId);
            if (!senderPlayer.RequestsFromMe.Contains(receiverId))
                senderPlayer.RequestsFromMe.Add(receiverId);

            var updatedReceiver = receiverPlayer.ToPlayerDocument();
            updatedReceiver.Rev = receiverDoc.Rev;
            var updatedSender = senderPlayer.ToPlayerDocument();
            updatedSender.Rev = senderDoc.Rev;

            await _playerDb.AddOrUpdateRangeAsync([updatedReceiver, updatedSender]);
            foreach (var regionServer in _regionServerConnections.Values)
            {
                regionServer.SendFriendUpdate(receiverId, null, receiverPlayer.RequestsFromFriends, null);
                regionServer.SendFriendUpdate(senderId, null, null, senderPlayer.RequestsFromMe);
            }
        }
        finally
        {
            _asyncLock.Release();
        }
        return true;
    }

    public void HaveRegionLoadPlayer(string regionServer, PlayerData playerData)
    {
        if (regionServer == "master")
        {
            Databases.PlayerDatabase.AddPlayer(playerData);
            return;
        }

        if (_regionServerConnections.TryGetValue(regionServer, out var connection))
        {
            connection.SendPlayerData(playerData);
        }
    }

    public async Task<ProfileData> GetProfileData(uint playerId)
    {
        var player = await GetPlayer(playerId);
        if (player != null)
        {
            return new ProfileData
            {
                Nickname = player.Nickname,
                SteamId = player.SteamId,
                League = player.League,
                Progression = player.Progression,
                MatchHistory = player.MatchHistory,
                HeroStats = player.HeroStats,
                GlobalStats = new GlobalStats(),
                SelectedBadges = player.Badges,
                LookingForFriends = player.LookingForFriends,
                FriendsCount = player.Friends.Count
            };
        }

        return new ProfileData
        {
            MatchHistory = [],
            HeroStats = [],
            LookingForFriends = false,
            FriendsCount = 0
        };
    }

    public async Task<List<SearchResult>> GetSearchResults(string pattern)
    {
        var docs = await _playerDb.FindAsync(s => s.Username.StartsWith(pattern));
        return docs.Select(doc => new SearchResult
        {
            PlayerId = doc.PlayerId,
            SteamId = doc.SteamId,
            Nickname = doc.Username
        }).ToList();
    }

    public async Task<List<SearchResult>> GetSearchResults(List<uint> playerIds)
    {
        var docs = await _playerDb.FindAsync(s => playerIds.Contains(s.PlayerId));
        return docs.Select(doc => new SearchResult
        {
            PlayerId = doc.PlayerId,
            SteamId = doc.SteamId,
            Nickname = doc.Username
        }).ToList();
    }

    public async Task<List<SearchResult>> GetSearchResults(List<ulong> steamIds)
    {
        var docs = await _playerDb.FindAsync(s => steamIds.Contains(s.SteamId));
        return docs.Select(doc => new SearchResult
        {
            PlayerId = doc.PlayerId,
            SteamId = doc.SteamId,
            Nickname = doc.Username
        }).ToList();
    }

    public async Task<List<LeagueLeaderboardRecord>> GetLeaderboard()
    {
        var docs = await _playerDb.FindAsync(
            s => s.RatingMean != Databases.DefaultMean || s.RatingDeviation != Databases.DefaultSd,
            s => s.RatingMean,
            CouchDB.Driver.Query.SortDirection.Descending,
            100);

        return docs.Select(PlayerData.FromPlayerDocument).Select((p, idx) => new LeagueLeaderboardRecord
        {
            PlayerId = p.PlayerId,
            SteamId = p.SteamId,
            PlayerName = p.Nickname,
            Points = (int)double.Ceiling(p.Rating.Mean * 100),
            Status = idx + 1,
            Wins = p.HeroStats.Sum(h => h.Wins),
            TotalMatches = p.HeroStats.Sum(h => h.TotalMatches),
            RegistrationTime = default,
            Region = p.Region
        }).ToList();
    }
}
