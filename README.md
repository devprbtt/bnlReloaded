# BnL Reloaded

This is the open source GitHub repo for the BNL private server recreation project.

---

## Client Setup

### 1. Launch Options

Right-click Block N Load in your Steam library → **Properties** → **Launch Options** and add the full path to the executable, e.g.:

```
"C:\Program Files (x86)\Steam\steamapps\common\BlockNLoad\Win64\BlockNLoad.exe" %COMMAND%
```

Adjust the path if your Steam library is in a different location.

### 2. Patch the Authentication Check

Use [dnSpy](https://github.com/dnSpy/dnSpy) to edit `Assembly-CSharp.dll` in
`..\Win64\BlockNLoad_Data\Managed` and make the `LoginLogic` function return `true`
unconditionally.

### 3. Redirect the Server IP

The client has the original server IP (`162.55.251.122`) hardcoded. Redirect it to your local server:

1. Use [hexed.it](https://hexed.it/) to open the dll, search for `162.55.251.122`,
   and replace those bytes with `bnlreloaded.co` (same length).
2. Replace the original dll with the edited one.
3. Add the following entry to `C:\Windows\System32\drivers\etc\hosts`:
   ```
   127.0.0.1 bnlreloaded.co
   ```

> The dll changes will be reverted if Steam verifies the game files. Keep a copy of
> the edited dll somewhere safe.

---

## Server Setup

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Apache CouchDB](https://couchdb.apache.org/#download) — see **[COUCHDB_SETUP.md](COUCHDB_SETUP.md)** for full installation and configuration instructions.

### Configuration

All server settings live in `Configs/configs.json`. Key fields:

| Field | Description |
|-------|-------------|
| `is_master` | `true` if this instance is the master server |
| `master_host` | IP the master server listens on |
| `region_host` | IP the region server listens on |
| `couch_db_host` | CouchDB URL (default `http://localhost:5984`) |
| `couch_db_user` | CouchDB admin username |
| `couch_db_password` | CouchDB admin password |

### First Run

1. Install and configure CouchDB — follow **[COUCHDB_SETUP.md](COUCHDB_SETUP.md)**.
2. Seed the catalogue into CouchDB (one-time) — instructions in **[COUCHDB_SETUP.md](COUCHDB_SETUP.md#4-seed-the-catalogue)**.
3. Run the server:
   ```
   dotnet run --project BNLReloadedServer
   ```

---

## Documentation

| Document | Description |
|----------|-------------|
| [COUCHDB_SETUP.md](COUCHDB_SETUP.md) | Installing CouchDB, creating credentials, seeding the catalogue, and connecting Hercules |
| [MIGRATION.md](MIGRATION.md) | Full record of the SQLite → CouchDB migration: what changed, why, and what remains |
