# CouchDB Migration Plan

Migrating BNL Reloaded Server from SQLite + binary-blob storage to Apache CouchDB,
enabling the entire dataset (players, catalogue, maps) to be managed via
[Hercules](https://github.com/toadmaninteractive/hercules).

---

## What Hercules Manages

Hercules is a **game data editor** built on CouchDB. It manages documents via
Igor-typed schemas — cards, heroes, maps, balance tuning. Player records also move
to CouchDB so everything lives in one place, but they are managed by the server,
not by Hercules directly.

---

## Legend

| Symbol | Meaning |
|--------|---------|
| ✅ | Done |
| 🔄 | In progress |
| ⬜ | Pending |
| 🚫 | Deferred / not applicable |

---

## Phase 1 — NuGet & Infrastructure ✅

### 1.1 — Replace SQLite package ✅

**File:** `BNLReloadedServer/BNLReloadedServer.csproj`

- Removed: `sqlite-net-pcl`
- Added: `CouchDB.NET 3.4.2`

### 1.2 — CouchDB connection config ✅

**Files changed:**
- `BNLReloadedServer/Database/Configs.cs` — added `CouchDbHost`, `CouchDbUser`, `CouchDbPassword`
- `BNLReloadedServer/Database/IConfigDatabase.cs` — exposed the three new fields
- `BNLReloadedServer/Database/ConfigDatabase.cs` — implemented them
- `Configs/configs.json` — added `couch_db_host`, `couch_db_user`, `couch_db_password`

> **Note:** Update `configs.json` with real CouchDB credentials before running.

---

## Phase 2 — Replace `PlayerRecord` with `PlayerDocument` ✅

### 2.1 — Delete `PlayerRecord.cs` ✅

`BNLReloadedServer/Database/PlayerRecord.cs` — **deleted**.

### 2.2 — Create `PlayerDocument.cs` ✅

**New file:** `BNLReloadedServer/Database/PlayerDocument.cs`

Inherits from `CouchDocument`. All `byte[]` blob fields replaced with typed properties.
Sub-types defined in the same file:

| Sub-type | Replaces |
|----------|---------|
| `LeagueDocument` | `byte[] league_info` |
| `ProgressionDocument` | `byte[] progression` |
| `XpInfoDocument` | `XpInfo` (nested in progression) |
| `LoadoutDocument` | `byte[] loadout_data` entries |
| `HeroStatsDocument` | `byte[] hero_stats` entries |
| `MatchHistoryDocument` | `byte[] match_history` entries |
| `TimeTrialDocument` | `byte[] time_trial_info` |

`Key` values are stored as their `uint Hash` represented as a decimal string.
`DateTimeOffset` values stored as ISO 8601 strings.

Document `_id` format: `"player:{steam_id}"`

---

## Phase 3 — Rewrite `PlayerData.cs` ✅

**File:** `BNLReloadedServer/Database/PlayerData.cs`

| Removed | Added |
|---------|-------|
| `ToPlayerRecord()` | `ToPlayerDocument()` |
| `FromPlayerRecord()` | `FromPlayerDocument()` |
| `WriteBadgeByteRecord` / `ReadBadgeByteRecord` | — |
| `WriteLoadoutByteRecord` / `ReadLoadoutByteRecord` | — |
| `WriteStatByteRecord` / `ReadStatByteRecord` | — |
| `WriteMatchByteRecord` / `ReadMatchByteRecord` | — |
| `WriteFriendByteRecord` / `ReadFriendByteRecord` | — |

`Write(BinaryWriter)` / `Read(BinaryReader)` — **unchanged** (network protocol).

`Key.FromHash(uint)` — **added to `Key.cs`** to enable round-tripping hash values
stored as strings back into `Key` structs.

---

## Phase 4 — Rewrite `MasterServerDatabase.cs` ✅

**File:** `BNLReloadedServer/Database/MasterServerDatabase.cs`

Full rewrite. SQLite removed, all queries rewritten against `CouchDatabase<PlayerDocument>`.

| Old | New |
|-----|-----|
| `SQLiteAsyncConnection` | `CouchDatabase<PlayerDocument>` |
| `Table<PlayerRecord>().Where(...)` | `FindAsync(selector)` |
| `InsertAsync` | `AddAsync` |
| `UpdateAsync` / `UpdateAllAsync` | `AddOrUpdateAsync` / `AddOrUpdateRangeAsync` |
| `_asyncLock` `SemaphoreSlim` | Kept — prevents intra-process lost-update races |

Constructor now takes `CouchClient` (injected from `Databases.InitializeCouchClient`).

Mango indexes created at startup:
- `idx_steam_id` on `steam_id`
- `idx_player_id` on `player_id`
- `idx_username` on `username`
- `idx_rating_mean` on `rating_mean`

---

## Phase 5 — Catalogue: `.cdb` binary → CouchDB documents ✅

### Files changed

| File | Action |
|------|--------|
| `CatalogueCache.cs` | Rewritten — loads cards from `CouchDatabase<CardDocument>`. Added `GetAllCardsAsync()` and `SeedCardsAsync()`. `CardDocument` defined here. |
| `CatalogueSerialization.cs` | Repurposed as **seed/import utility only**. `.cdb` bootstrap code removed. `ReadCardsFromJson` + `ReadCardsFromCdb` kept for one-time seeding. |
| `ServerCatalogue.cs` | Constructor now calls `CatalogueCache.GetAllCardsAsync()` instead of loading binary cache. |

### Seeding CouchDB from existing catalogue.json

Before first run, call:
```csharp
await CatalogueSerialization.SeedFromJsonAsync("Cache/catalogue.json");
// or from .cdb:
await CatalogueSerialization.SeedFromCdbAsync("Cache/cdb");
```

Cards are stored in the `bnl_catalogue` database with `_id = "card:{card_id}"`.

### Files unchanged

`CatalogueFactory.cs`, `CatalogueStringHelper.cs`, `CatalogueHelper.cs`, `Catalogue.cs`

---

## Phase 6 — Maps: JSON files → CouchDB documents 🚫 Deferred

Map loading is **not migrated**. Maps remain on the filesystem (`Maps/` folder).

**Reason:** Each map is a folder containing `card.json`, `data.json`, JWT-signed
`workshopData`, and compressed `editorData` — a format too complex to flatten into
CouchDB documents without significant redesign. The existing `MapDatabase.cs`
file-based loader works correctly and is retained unchanged.

Maps can be revisited in a future phase if Hercules-based map editing is required.

---

## Phase 7 — `Databases.cs` wiring ✅

**File:** `BNLReloadedServer/Database/Databases.cs`

- Removed: `PlayerDatabaseFile` static path property
- Added: `CouchClient` static property
- Added: `InitializeCouchClient(host, user, password)` — call once at startup
- `MasterServerDatabase` lazy constructor now validates `CouchClient` is set

---

## Phase 8 — `RunServer.cs` bootstrap ✅

**File:** `BNLReloadedServer/RunServer.cs`

- Removed: all `.cdb` / JSON serialization bootstrap (`CatalogueSerialization.*`, `FileSystemWatcher`)
- Added: `Databases.InitializeCouchClient(...)` at startup before any DB access
- `refreshCdb` console command updated to call `CatalogueCache.GetAllCardsAsync()`

---

## Files Unchanged

| File | Reason |
|------|--------|
| `IPlayerDatabase.cs` | No DB coupling |
| `IMasterServerDatabase.cs` | No DB coupling |
| `IMapDatabase.cs` | No DB coupling |
| `IRegionServerDatabase.cs` | No DB coupling |
| `PlayerDatabase.cs` | In-memory region cache |
| `RegionServerDatabase.cs` | In-memory state only |
| `GameInstance.cs` | No DB coupling |
| `DummyConfigDatabase.cs` | No DB coupling |
| `DummyPlayerDatabase.cs` | No DB coupling |
| `MapDatabase.cs` | File-based, deferred (Phase 6) |
| `CatalogueFactory.cs` | Pure in-memory logic |
| `CatalogueHelper.cs` | Pure in-memory logic |
| `CatalogueStringHelper.cs` | Pure in-memory logic |
| `Catalogue.cs` | Pure in-memory logic |
| All `Service/` files | No DB coupling |
| All `BaseTypes/` files | No DB coupling (except `Key.cs`) |

**`Key.cs` change:** Added `Key.FromHash(uint hash)` static factory to enable
round-tripping `uint` hash values stored as strings in CouchDB back into `Key` structs.

---

## One-Time Data Migration

After the server is working against CouchDB, run these once:

### 1. Seed the catalogue

```csharp
// Requires CouchClient to be initialized first
Databases.InitializeCouchClient(host, user, password);
await CatalogueSerialization.SeedFromJsonAsync("Cache/catalogue.json");
```

### 2. Migrate existing player data (SQLite → CouchDB)

Use the `PlayerDataMigrator` console project at `PlayerDataMigrator/`:

```
dotnet run --project PlayerDataMigrator -- PlayerData/playerData.db http://localhost:5984 <user> <password>
```

The tool contains self-contained copies of `PlayerRecord` and the recovered binary
blob deserializers from git history. It is idempotent — safe to re-run.

---

## Change Log

| Date | Phase | Description |
|------|-------|-------------|
| 2026-05-08 | 1.1 | Replaced `sqlite-net-pcl` with `CouchDB.NET 3.4.2` in `.csproj` |
| 2026-05-08 | 1.2 | Added CouchDB connection fields to `Configs`, `IConfigDatabase`, `ConfigDatabase`, `configs.json` |
| 2026-05-08 | 2 | Created `PlayerDocument.cs` with typed sub-documents; deleted `PlayerRecord.cs` |
| 2026-05-08 | 3 | Rewrote `PlayerData.cs` — replaced blob methods with `ToPlayerDocument`/`FromPlayerDocument`; added `Key.FromHash()` |
| 2026-05-08 | 4 | Rewrote `MasterServerDatabase.cs` against CouchDB.NET |
| 2026-05-08 | 5 | Rewrote `CatalogueCache.cs`; repurposed `CatalogueSerialization.cs` as seed utility; updated `ServerCatalogue.cs` |
| 2026-05-08 | 6 | Deferred — map loading stays file-based |
| 2026-05-08 | 7 | Updated `Databases.cs` — `CouchClient` singleton, removed `PlayerDatabaseFile` |
| 2026-05-08 | 8 | Updated `RunServer.cs` — removed `.cdb` bootstrap, added CouchDB init |
| 2026-05-08 | Data migration | Added `PlayerDataMigrator/` console project — reads SQLite `playerData.db`, writes each player as a `PlayerDocument` to CouchDB |
