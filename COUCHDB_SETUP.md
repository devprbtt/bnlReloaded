# CouchDB Setup Guide

This guide walks through installing and configuring Apache CouchDB for use with
BNL Reloaded Server. CouchDB replaces the previous SQLite database and enables
game data to be managed via [Hercules](https://github.com/toadmaninteractive/hercules).

---

## 1. Install CouchDB

1. Go to https://couchdb.apache.org/#download and download the **Windows installer** (`.exe`).
2. Run the installer.
3. When prompted, select **Single Node** as the node type.
4. Set the bind address to `127.0.0.1`.
5. When prompted for an **Admin password**, enter the password from your `Configs/configs.json`
   (`couch_db_password` field). Do **not** use the default — use the generated value already
   in the config file.
6. Complete the installation. CouchDB will register itself as a Windows service and start automatically.

---

## 2. Create the Admin User

The installer creates an admin account using the password you entered, but the
**username** it creates is `admin` by default. Since `configs.json` uses a custom
username (`couch_db_user`), you need to create that user manually.

### Via Fauxton (web UI)

1. Open http://localhost:5984/_utils in your browser.
2. Log in with username `admin` and the password you set during installation.
3. Go to **Account** → **Create Server Admin**.
4. Enter the username and password from `configs.json` (`couch_db_user` / `couch_db_password`).
5. Click **Create Admin**.

### Via curl

```bash
curl -X PUT http://admin:<your-install-password>@localhost:5984/_node/nonode@nohost/_config/admins/<couch_db_user> \
     -d '"<couch_db_password>"'
```

Replace `<your-install-password>`, `<couch_db_user>`, and `<couch_db_password>` with
the values from `configs.json`.

---

## 3. Verify Connectivity

Run the following and confirm you get a JSON response with `"ok": true`:

```bash
curl http://<couch_db_user>:<couch_db_password>@localhost:5984/
```

---

## 4. Seed the Catalogue

Before starting the server for the first time, the catalogue must be imported from
the existing `Cache/catalogue.json` into CouchDB.

Add a temporary call at the top of `RunServer.cs` (after `InitializeCouchClient`):

```csharp
await CatalogueSerialization.SeedFromJsonAsync(
    Path.Combine(Databases.CacheFolderPath, "catalogue.json"));
```

Run the server once — the seed will bulk-write all card documents into the
`bnl_catalogue` database. Remove the seed call afterward so it doesn't re-run
on every startup.

Alternatively, seed from a legacy `.cdb` file:

```csharp
await CatalogueSerialization.SeedFromCdbAsync(
    Path.Combine(Databases.CacheFolderPath, "cdb"));
```

---

## 5. Migrate Existing Player Data (SQLite → CouchDB)

If you have an existing `PlayerData/playerData.db` from a previous server run,
use the included `PlayerDataMigrator` tool to move all player records into CouchDB.

```
dotnet run --project PlayerDataMigrator -- <db-path> <couch-host> <couch-user> <couch-password>
```

Example:

```
dotnet run --project PlayerDataMigrator -- PlayerData/playerData.db http://localhost:5984 sHWb_rc83MaTtigyCm0VzQ AT7Eq6zPeXjzPX5ygSEb3NKWIMsC-yj4
```

The tool is idempotent — running it again will skip players already in CouchDB.
Each migrated player is printed with `OK`, `SKIP`, or `FAIL` status.

---

## 6. Verify Databases in Fauxton

After seeding, open http://localhost:5984/_utils and confirm:

| Database | Contents |
|----------|---------|
| `bnl_players` | Player documents (created on first login) |
| `bnl_catalogue` | Card documents (created by seed) |

---

## 7. configs.json Reference

| Field | Description |
|-------|-------------|
| `couch_db_host` | CouchDB base URL, e.g. `http://localhost:5984` |
| `couch_db_user` | Admin username |
| `couch_db_password` | Admin password |

> **Keep `configs.json` out of version control if it contains real credentials.**
> The file is already listed in `.gitignore` for this reason — verify before committing.

---

## 8. Using Hercules for Game Data Editing

[Hercules](https://github.com/toadmaninteractive/hercules) connects directly to
CouchDB and allows editing card/game data documents via a schema-driven UI.

1. Download and install Hercules from the releases page.
2. Connect it to `http://localhost:5984` using the credentials from `configs.json`.
3. Select the `bnl_catalogue` database to browse and edit card documents.

Schema definitions (Igor format) for Hercules are not yet written — this is the
next step after the server is confirmed working against CouchDB.
