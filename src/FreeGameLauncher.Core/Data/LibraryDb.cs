using Microsoft.Data.Sqlite;

namespace FreeGameLauncher.Core.Data;

/// <summary>
/// The library database. Each call opens its own pooled connection, so it is safe from any thread.
/// Times are stored as UTC ISO-8601 text.
/// </summary>
public sealed class LibraryDb
{
    readonly string connectionString;
    public string FilePath { get; }

    LibraryDb(string path)
    {
        FilePath = path;
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = true }.ToString();
    }

    public static LibraryDb Open(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var db = new LibraryDb(path);
        db.Migrate();
        return db;
    }

    internal SqliteConnection Connect()
    {
        var c = new SqliteConnection(connectionString);
        c.Open();
        return c;
    }

    // Numbered migrations: append only, never edit a shipped one.
    static readonly string[] Migrations =
    [
        """
        CREATE TABLE games (
            id INTEGER PRIMARY KEY,
            source TEXT NOT NULL,
            source_id TEXT NOT NULL,
            scanned_title TEXT NOT NULL,
            install_path TEXT,
            exe_path TEXT,
            launch_target TEXT NOT NULL,
            size INTEGER,
            installed INTEGER NOT NULL DEFAULT 1,
            detected_account_id TEXT,
            first_seen TEXT NOT NULL,
            last_seen TEXT NOT NULL,
            is_new INTEGER NOT NULL DEFAULT 1,
            UNIQUE (source, source_id)
        );
        CREATE TABLE game_user_data (
            game_id INTEGER PRIMARY KEY REFERENCES games(id) ON DELETE CASCADE,
            custom_title TEXT, custom_cover TEXT,
            favourite INTEGER NOT NULL DEFAULT 0, hidden INTEGER NOT NULL DEFAULT 0,
            notes TEXT, account_id TEXT, arguments TEXT, working_dir TEXT,
            run_as_admin INTEGER NOT NULL DEFAULT 0, process_name TEXT
        );
        CREATE TABLE accounts (
            id INTEGER PRIMARY KEY,
            source TEXT NOT NULL, source_account_id TEXT NOT NULL,
            login_name TEXT NOT NULL, display_name TEXT NOT NULL,
            nickname TEXT, colour TEXT, last_used TEXT,
            forgotten INTEGER NOT NULL DEFAULT 0,
            UNIQUE (source, source_account_id)
        );
        CREATE TABLE sessions (
            id INTEGER PRIMARY KEY,
            game_id INTEGER NOT NULL REFERENCES games(id) ON DELETE CASCADE,
            account_id TEXT, started_at TEXT NOT NULL, ended_at TEXT, result TEXT
        );
        CREATE INDEX ix_sessions_game ON sessions(game_id);
        CREATE TABLE exclusions (
            source TEXT NOT NULL, source_id TEXT NOT NULL, title TEXT NOT NULL, removed_at TEXT NOT NULL,
            PRIMARY KEY (source, source_id)
        );
        CREATE TABLE tags (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE);
        CREATE TABLE game_tags (
            game_id INTEGER NOT NULL REFERENCES games(id) ON DELETE CASCADE,
            tag_id INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
            PRIMARY KEY (game_id, tag_id)
        );
        """,
        // v2: playtime and last played as the launcher itself recorded them (Steam, Epic, Battle.net).
        """
        ALTER TABLE games ADD COLUMN launcher_playtime INTEGER;
        ALTER TABLE games ADD COLUMN launcher_last_played TEXT;
        """,
    ];

    void Migrate()
    {
        using var c = Connect();
        var version = Convert.ToInt32(Scalar(c, null, "PRAGMA user_version"));
        if (version >= Migrations.Length) return;
        if (version > 0)
        {
            // Back up before changing an existing database.
            var backup = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(FilePath))!, "backups", $"library-before-v{version + 1}-{DateTime.UtcNow:yyyyMMddHHmmss}.db");
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            Exec(c, null, $"VACUUM INTO '{backup.Replace("'", "''")}'");
        }
        for (var v = version; v < Migrations.Length; v++)
        {
            using var tx = c.BeginTransaction();
            Exec(c, tx, Migrations[v]);
            Exec(c, tx, $"PRAGMA user_version = {v + 1}");
            tx.Commit();
        }
    }

    /// <summary>Copies the database to a file (backup), safely while in use.</summary>
    public void BackupTo(string file)
    {
        if (File.Exists(file)) File.Delete(file);
        using var c = Connect();
        Exec(c, null, $"VACUUM INTO '{file.Replace("'", "''")}'");
    }

    // ---- helpers ----

    internal static string Iso(DateTime t) => t.ToUniversalTime().ToString("O");
    internal static DateTime FromIso(string s) => DateTime.Parse(s, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();

    internal static SqliteCommand Cmd(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] ps)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    internal static int Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] ps)
    {
        using var cmd = Cmd(c, tx, sql, ps);
        return cmd.ExecuteNonQuery();
    }

    internal static object? Scalar(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] ps)
    {
        using var cmd = Cmd(c, tx, sql, ps);
        return cmd.ExecuteScalar();
    }

    int Exec(string sql, params (string, object?)[] ps)
    {
        using var c = Connect();
        return Exec(c, null, sql, ps);
    }

    static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    // ---- games ----

    const string GameSelect = """
        SELECT g.id, g.source, g.source_id, g.scanned_title, g.install_path, g.exe_path, g.launch_target, g.size,
               g.installed, g.detected_account_id, g.first_seen, g.last_seen, g.is_new,
               u.custom_title, u.custom_cover, IFNULL(u.favourite, 0), IFNULL(u.hidden, 0), u.notes, u.account_id,
               u.arguments, u.working_dir, IFNULL(u.run_as_admin, 0), u.process_name,
               -- The launcher's own total already includes time played through this app, so take the larger, never the sum.
               MAX(IFNULL(g.launcher_playtime, 0), (SELECT IFNULL(SUM(ROUND((julianday(s.ended_at) - julianday(s.started_at)) * 86400)), 0) FROM sessions s WHERE s.game_id = g.id AND s.ended_at IS NOT NULL)),
               NULLIF(MAX(IFNULL(g.launcher_last_played, ''), IFNULL((SELECT MAX(s.started_at) FROM sessions s WHERE s.game_id = g.id), '')), ''),
               (SELECT group_concat(t.name, char(31)) FROM game_tags gt JOIN tags t ON t.id = gt.tag_id WHERE gt.game_id = g.id),
               EXISTS (SELECT 1 FROM exclusions e WHERE e.source = g.source AND e.source_id = g.source_id)
        FROM games g LEFT JOIN game_user_data u ON u.game_id = g.id
        """;

    static Game ReadGame(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0), Source = r.GetString(1), SourceId = r.GetString(2), ScannedTitle = r.GetString(3),
        InstallPath = Str(r, 4), ExePath = Str(r, 5), LaunchTarget = r.GetString(6), SizeBytes = r.IsDBNull(7) ? null : r.GetInt64(7),
        Installed = r.GetBoolean(8), DetectedAccount = Str(r, 9), FirstSeen = FromIso(r.GetString(10)), LastSeen = FromIso(r.GetString(11)),
        IsNew = r.GetBoolean(12), CustomTitle = Str(r, 13), CustomCover = Str(r, 14), Favourite = r.GetBoolean(15), Hidden = r.GetBoolean(16),
        Notes = Str(r, 17), AccountId = Str(r, 18), Arguments = Str(r, 19), WorkingDir = Str(r, 20), RunAsAdmin = r.GetBoolean(21),
        ProcessName = Str(r, 22), Playtime = TimeSpan.FromSeconds(r.GetDouble(23)),
        LastPlayed = r.IsDBNull(24) ? null : FromIso(r.GetString(24)),
        Tags = r.IsDBNull(25) ? [] : r.GetString(25).Split('\u001f').Order(StringComparer.OrdinalIgnoreCase).ToList(),
        Removed = r.GetBoolean(26),
    };

    /// <summary>All games, including removed ones (check Game.Removed).</summary>
    public Task<List<Game>> GetGamesAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        using var c = Connect();
        using var cmd = Cmd(c, null, GameSelect);
        using var r = cmd.ExecuteReader();
        var list = new List<Game>();
        while (r.Read()) list.Add(ReadGame(r));
        return list;
    }, ct);

    public Task<Game?> GetGameAsync(long id) => Task.Run(() =>
    {
        using var c = Connect();
        using var cmd = Cmd(c, null, GameSelect + " WHERE g.id = $id", ("$id", id));
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadGame(r) : null;
    });

    /// <summary>Adds a manual game with a generated id.</summary>
    public Task<long> AddManualGameAsync(string title, string exePath, string? arguments = null, string? workingDir = null, bool runAsAdmin = false, string? sourceId = null) => Task.Run(() =>
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        var now = Iso(DateTime.UtcNow);
        using var cmd = Cmd(c, tx, """
            INSERT INTO games (source, source_id, scanned_title, install_path, exe_path, launch_target, installed, first_seen, last_seen, is_new)
            VALUES ($s, $sid, $t, $dir, $exe, $exe, 1, $now, $now, 1) RETURNING id
            """, ("$s", SourceIds.Manual), ("$sid", sourceId ?? Guid.NewGuid().ToString("N")), ("$t", title),
            ("$dir", Path.GetDirectoryName(exePath)), ("$exe", exePath), ("$now", now));
        var id = (long)cmd.ExecuteScalar()!;
        Exec(c, tx, "INSERT INTO game_user_data (game_id, arguments, working_dir, run_as_admin) VALUES ($id, $a, $w, $adm)",
            ("$id", id), ("$a", arguments), ("$w", workingDir), ("$adm", runAsAdmin));
        tx.Commit();
        return id;
    });

    /// <summary>Points a manual game at a new exe (Locate, or editing the exe).</summary>
    public Task SetManualExeAsync(long gameId, string exePath) => Task.Run(() => Exec(
        "UPDATE games SET exe_path = $e, launch_target = $e, install_path = $d, installed = 1 WHERE id = $id AND source = $m",
        ("$e", exePath), ("$d", Path.GetDirectoryName(exePath)), ("$id", gameId), ("$m", SourceIds.Manual)));

    void EnsureUserData(SqliteConnection c, SqliteTransaction? tx, long gameId) =>
        Exec(c, tx, "INSERT OR IGNORE INTO game_user_data (game_id) VALUES ($id)", ("$id", gameId));

    Task SetFlagAsync(string column, IEnumerable<long> ids, bool value) => Task.Run(() =>
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        foreach (var id in ids)
        {
            EnsureUserData(c, tx, id);
            Exec(c, tx, $"UPDATE game_user_data SET {column} = $v WHERE game_id = $id", ("$v", value), ("$id", id));
        }
        tx.Commit();
    });

    public Task SetFavouriteAsync(IEnumerable<long> ids, bool value) => SetFlagAsync("favourite", ids, value);
    public Task SetHiddenAsync(IEnumerable<long> ids, bool value) => SetFlagAsync("hidden", ids, value);

    public Task MarkSeenAsync(long gameId) => Task.Run(() => Exec("UPDATE games SET is_new = 0 WHERE id = $id", ("$id", gameId)));
    public Task MarkAllSeenAsync() => Task.Run(() => Exec("UPDATE games SET is_new = 0"));

    public Task SaveEditsAsync(long gameId, GameEdits e) => Task.Run(() =>
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        EnsureUserData(c, tx, gameId);
        static object? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        Exec(c, tx, """
            UPDATE game_user_data SET custom_title = $t, custom_cover = $cv, notes = $n, account_id = $a,
                arguments = $args, working_dir = $w, run_as_admin = $adm, process_name = $p WHERE game_id = $id
            """, ("$t", N(e.CustomTitle)), ("$cv", N(e.CustomCover)), ("$n", N(e.Notes)), ("$a", N(e.AccountId)),
            ("$args", N(e.Arguments)), ("$w", N(e.WorkingDir)), ("$adm", e.RunAsAdmin), ("$p", N(e.ProcessName)), ("$id", gameId));
        tx.Commit();
    });

    /// <summary>Back to scanned values. Keeps favourite, hidden, tags and playtime.</summary>
    public Task ResetEditsAsync(long gameId) => SaveEditsAsync(gameId, new GameEdits(null, null, null, null, null, null, false, null));

    /// <summary>Remember the account chosen on first play (plan section 5 rule 4).</summary>
    public Task SetAccountAsync(long gameId, string accountId) => Task.Run(() =>
    {
        using var c = Connect();
        EnsureUserData(c, null, gameId);
        Exec(c, null, "UPDATE game_user_data SET account_id = $a WHERE game_id = $id", ("$a", accountId), ("$id", gameId));
    });

    // ---- remove / restore ----

    /// <summary>Removes games from the library. Files stay on disk, and sync will not add them back.</summary>
    public Task RemoveAsync(IEnumerable<long> ids) => Task.Run(() =>
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        foreach (var id in ids)
            Exec(c, tx, """
                INSERT OR REPLACE INTO exclusions (source, source_id, title, removed_at)
                SELECT g.source, g.source_id, COALESCE(u.custom_title, g.scanned_title), $now
                FROM games g LEFT JOIN game_user_data u ON u.game_id = g.id WHERE g.id = $id
                """, ("$id", id), ("$now", Iso(DateTime.UtcNow)));
        tx.Commit();
    });

    public Task RestoreAsync(long gameId) => Task.Run(() => Exec(
        "DELETE FROM exclusions WHERE (source, source_id) = (SELECT source, source_id FROM games WHERE id = $id)", ("$id", gameId)));

    public Task<List<RemovedGame>> GetRemovedAsync() => Task.Run(() =>
    {
        using var c = Connect();
        using var cmd = Cmd(c, null, """
            SELECT g.id, e.source, e.source_id, e.title, e.removed_at FROM exclusions e
            JOIN games g ON g.source = e.source AND g.source_id = e.source_id ORDER BY e.removed_at DESC
            """);
        using var r = cmd.ExecuteReader();
        var list = new List<RemovedGame>();
        while (r.Read()) list.Add(new RemovedGame(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), FromIso(r.GetString(4))));
        return list;
    });

    // ---- tags ----

    public Task AddTagAsync(IEnumerable<long> ids, string tag) => Task.Run(() =>
    {
        tag = tag.Trim();
        if (tag.Length == 0) return;
        using var c = Connect();
        using var tx = c.BeginTransaction();
        Exec(c, tx, "INSERT OR IGNORE INTO tags (name) VALUES ($n)", ("$n", tag));
        foreach (var id in ids)
            Exec(c, tx, "INSERT OR IGNORE INTO game_tags (game_id, tag_id) SELECT $id, id FROM tags WHERE name = $n", ("$id", id), ("$n", tag));
        tx.Commit();
    });

    public Task RemoveTagAsync(long gameId, string tag) => Task.Run(() =>
    {
        using var c = Connect();
        Exec(c, null, "DELETE FROM game_tags WHERE game_id = $id AND tag_id = (SELECT id FROM tags WHERE name = $n)", ("$id", gameId), ("$n", tag));
        Exec(c, null, "DELETE FROM tags WHERE id NOT IN (SELECT tag_id FROM game_tags)");
    });

    public Task<List<string>> GetTagsAsync() => Task.Run(() =>
    {
        using var c = Connect();
        using var cmd = Cmd(c, null, "SELECT name FROM tags ORDER BY name COLLATE NOCASE");
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    });

    // ---- accounts ----

    public Task UpsertAccountsAsync(string source, IEnumerable<(string Id, string Login, string Display)> accounts) => Task.Run(() =>
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        foreach (var a in accounts)
            Exec(c, tx, """
                INSERT INTO accounts (source, source_account_id, login_name, display_name) VALUES ($s, $id, $l, $d)
                ON CONFLICT (source, source_account_id) DO UPDATE SET login_name = $l, display_name = $d
                """, ("$s", source), ("$id", a.Id), ("$l", a.Login), ("$d", a.Display));
        tx.Commit();
    });

    public Task<List<Account>> GetAccountsAsync(bool includeForgotten = false) => Task.Run(() =>
    {
        using var c = Connect();
        using var cmd = Cmd(c, null, "SELECT source, source_account_id, login_name, display_name, nickname, colour, last_used, forgotten FROM accounts"
            + (includeForgotten ? "" : " WHERE forgotten = 0") + " ORDER BY display_name COLLATE NOCASE");
        using var r = cmd.ExecuteReader();
        var list = new List<Account>();
        while (r.Read())
            list.Add(new Account(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), Str(r, 4), Str(r, 5),
                r.IsDBNull(6) ? null : FromIso(r.GetString(6)), r.GetBoolean(7)));
        return Account.TellApart(list);
    });

    public Task SetAccountLookAsync(string source, string id, string? nickname, string? colour) => Task.Run(() => Exec(
        "UPDATE accounts SET nickname = $n, colour = $c WHERE source = $s AND source_account_id = $id",
        ("$n", string.IsNullOrWhiteSpace(nickname) ? null : nickname.Trim()), ("$c", colour), ("$s", source), ("$id", id)));

    public Task SetAccountForgottenAsync(string source, string id, bool forgotten) => Task.Run(() => Exec(
        "UPDATE accounts SET forgotten = $f WHERE source = $s AND source_account_id = $id", ("$f", forgotten), ("$s", source), ("$id", id)));

    public Task TouchAccountAsync(string source, string id) => Task.Run(() => Exec(
        "UPDATE accounts SET last_used = $t WHERE source = $s AND source_account_id = $id", ("$t", Iso(DateTime.UtcNow)), ("$s", source), ("$id", id)));

    // ---- sessions ----

    public Task<long> StartSessionAsync(long gameId, string? accountId, DateTime startedAt) => Task.Run(() =>
    {
        using var c = Connect();
        using var cmd = Cmd(c, null, "INSERT INTO sessions (game_id, account_id, started_at) VALUES ($g, $a, $t) RETURNING id",
            ("$g", gameId), ("$a", accountId), ("$t", Iso(startedAt)));
        var id = (long)cmd.ExecuteScalar()!;
        Exec(c, null, "UPDATE games SET is_new = 0 WHERE id = $g", ("$g", gameId));
        return id;
    });

    public Task EndSessionAsync(long sessionId, DateTime endedAt, string result) => Task.Run(() => Exec(
        "UPDATE sessions SET ended_at = $t, result = $r WHERE id = $id", ("$t", Iso(endedAt)), ("$r", result), ("$id", sessionId)));

    /// <summary>Deletes a session (e.g. shorter than the minimum to count).</summary>
    public Task DeleteSessionAsync(long sessionId) => Task.Run(() => Exec("DELETE FROM sessions WHERE id = $id", ("$id", sessionId)));

    /// <summary>Closes sessions left open by a crash. Ends them at their start, so they add no playtime we cannot prove.</summary>
    public Task<int> CloseOpenSessionsAsync() => Task.Run(() => Exec(
        "UPDATE sessions SET ended_at = started_at, result = 'interrupted' WHERE ended_at IS NULL"));

    public Task AddSessionAsync(long gameId, string? accountId, DateTime start, DateTime end, string result) => Task.Run(() => Exec(
        "INSERT INTO sessions (game_id, account_id, started_at, ended_at, result) VALUES ($g, $a, $s, $e, $r)",
        ("$g", gameId), ("$a", accountId), ("$s", Iso(start)), ("$e", Iso(end)), ("$r", result)));

    /// <summary>
    /// The app is closing while a game is tracked: ends its session now, so the time played so far is kept.
    /// A session shorter than <paramref name="shortest"/> is deleted, as when a game ends.
    /// </summary>
    public void EndOpenSessions(DateTime now, TimeSpan shortest)
    {
        Exec("DELETE FROM sessions WHERE ended_at IS NULL AND started_at > $c", ("$c", Iso(now - shortest)));
        Exec("UPDATE sessions SET ended_at = $t, result = 'app closed' WHERE ended_at IS NULL", ("$t", Iso(now)));
    }

    /// <summary>
    /// Replaces the database with a backup copy. The backup is checked first; if anything fails after that, the
    /// database is put back as it was, so a bad file never costs the library.
    /// </summary>
    public void RestoreFrom(string backupFile)
    {
        CheckBackup(backupFile);
        SqliteConnection.ClearAllPools();
        var undo = FilePath + ".before-restore";
        File.Copy(FilePath, undo, overwrite: true);
        try
        {
            File.Copy(backupFile, FilePath, overwrite: true);
            Migrate();
        }
        catch
        {
            SqliteConnection.ClearAllPools();
            File.Copy(undo, FilePath, overwrite: true);
            throw;
        }
        finally { File.Delete(undo); }
    }

    /// <summary>Throws when the file is not a sound library of this app's version or older.</summary>
    static void CheckBackup(string file)
    {
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            c.Open();
            var version = Convert.ToInt32(Scalar(c, null, "PRAGMA user_version"));
            if (version < 1 || version > Migrations.Length) throw new InvalidDataException(version < 1 ? "The file is not a library backup." : "The backup was made by a newer version of the app.");
            if (Scalar(c, null, "PRAGMA quick_check") as string != "ok") throw new InvalidDataException("The backup file is damaged.");
        }
        catch (SqliteException e) { throw new InvalidDataException("The file is not a library backup.", e); }
    }

    public Task ClearPlaytimeAsync() => Task.Run(() => Exec("DELETE FROM sessions"));

    /// <summary>The size the app measured for a game whose launcher tells none.</summary>
    public Task SetSizeAsync(long gameId, long bytes) => Task.Run(() => Exec("UPDATE games SET size = $z WHERE id = $id", ("$z", bytes), ("$id", gameId)));

    /// <summary>
    /// Forgets the games a launcher or folder found that are no longer installed, with their edits, tags and playtime
    /// (they come back as new games if installed again). Games added by hand stay: their file may only have moved.
    /// Games on the removed list stay too, or they could not be restored from it. Returns how many went.
    /// </summary>
    public Task<int> ForgetNotInstalledAsync() => Task.Run(() => Exec("""
        DELETE FROM games WHERE installed = 0 AND source <> $m
          AND NOT EXISTS (SELECT 1 FROM exclusions e WHERE e.source = games.source AND e.source_id = games.source_id)
        """, ("$m", SourceIds.Manual)));

    /// <summary>How many games a backup file holds, or null when it cannot be read as a library.</summary>
    public static int? GamesIn(string backupFile)
    {
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backupFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            c.Open();
            return Convert.ToInt32(Scalar(c, null, "SELECT COUNT(*) FROM games"));
        }
        catch (SqliteException) { return null; }
    }

    /// <summary>
    /// "Clear and scan again": forgets every game a launcher or game folder found (with its edits, tags and sessions) and the
    /// removed list, so the next sync starts fresh. Games added by hand cannot be found again, so they stay.
    /// </summary>
    public Task ClearScannedGamesAsync() => Task.Run(() =>
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        Exec(c, tx, "DELETE FROM games WHERE source <> $m", ("$m", SourceIds.Manual));
        Exec(c, tx, "DELETE FROM exclusions WHERE source <> $m", ("$m", SourceIds.Manual));
        tx.Commit();
    });

    /// <summary>Finished sessions of every game that started at or after <paramref name="sinceUtc"/>.</summary>
    public Task<List<Session>> GetSessionsSinceAsync(DateTime sinceUtc) => Task.Run(() =>
    {
        using var c = Connect();
        using var cmd = Cmd(c, null, "SELECT id, game_id, account_id, started_at, ended_at, result FROM sessions WHERE ended_at IS NOT NULL AND started_at >= $t", ("$t", Iso(sinceUtc)));
        using var r = cmd.ExecuteReader();
        var list = new List<Session>();
        while (r.Read())
            list.Add(new Session(r.GetInt64(0), r.GetInt64(1), Str(r, 2), FromIso(r.GetString(3)), FromIso(r.GetString(4)), Str(r, 5)));
        return list;
    });

    public Task<List<Session>> GetSessionsAsync(long gameId) => Task.Run(() =>
    {
        using var c = Connect();
        using var cmd = Cmd(c, null, "SELECT id, game_id, account_id, started_at, ended_at, result FROM sessions WHERE game_id = $g ORDER BY started_at DESC", ("$g", gameId));
        using var r = cmd.ExecuteReader();
        var list = new List<Session>();
        while (r.Read())
            list.Add(new Session(r.GetInt64(0), r.GetInt64(1), Str(r, 2), FromIso(r.GetString(3)), r.IsDBNull(4) ? null : FromIso(r.GetString(4)), Str(r, 5)));
        return list;
    });

    // ---- sync ----

    /// <summary>
    /// Applies scan results in one transaction (plan section 6). Only scanned columns are written;
    /// user data, exclusions and hidden state are never touched.
    /// </summary>
    public Task<SyncSummary> ApplyScansAsync(IReadOnlyList<(string Source, ScanResult Result)> scans, DateTime now) => Task.Run(() =>
    {
        int added = 0, updated = 0, notInstalled = 0;
        var warnings = new List<string>();
        var nowIso = Iso(now);
        using var c = Connect();
        using var tx = c.BeginTransaction();

        foreach (var (source, result) in scans)
        {
            warnings.AddRange(result.Warnings.Select(w => $"{SourceIds.DisplayName(source)}: {w}"));
            var seen = new HashSet<string>();
            foreach (var g in result.Games)
            {
                seen.Add(g.SourceId);
                var excluded = Scalar(c, tx, "SELECT 1 FROM exclusions WHERE source = $s AND source_id = $id", ("$s", source), ("$id", g.SourceId)) is not null;
                if (excluded) continue;
                // Launcher playtime is not a change worth counting: it moves every time a game is played.
                var playtime = g.Playtime is { } pt ? (object)(long)pt.TotalSeconds : null;
                var lastPlayed = g.LastPlayed is { } lp ? Iso(lp) : null;
                void WritePlaytime(long id) => Exec(c, tx, """
                    UPDATE games SET launcher_playtime = $pt, launcher_last_played = $lp
                    WHERE id = $id AND (launcher_playtime IS NOT $pt OR launcher_last_played IS NOT $lp)
                    """, ("$pt", playtime), ("$lp", lastPlayed), ("$id", id));

                using var find = Cmd(c, tx, """
                    SELECT id, scanned_title, install_path, exe_path, launch_target, size, installed, detected_account_id
                    FROM games WHERE source = $s AND source_id = $id
                    """, ("$s", source), ("$id", g.SourceId));
                using var r = find.ExecuteReader();
                if (!r.Read())
                {
                    r.Close();
                    Exec(c, tx, """
                        INSERT INTO games (source, source_id, scanned_title, install_path, exe_path, launch_target, size, installed, detected_account_id, first_seen, last_seen, is_new, launcher_playtime, launcher_last_played)
                        VALUES ($s, $id, $t, $p, $e, $l, $z, 1, $a, $now, $now, 1, $pt, $lp)
                        """, ("$s", source), ("$id", g.SourceId), ("$t", g.Title), ("$p", g.InstallPath), ("$e", g.ExePath),
                        ("$l", g.LaunchTarget), ("$z", g.SizeBytes), ("$a", g.DetectedAccount), ("$now", nowIso), ("$pt", playtime), ("$lp", lastPlayed));
                    added++;
                    continue;
                }
                var changed = r.GetString(1) != g.Title || Str(r, 2) != g.InstallPath || Str(r, 3) != g.ExePath || r.GetString(4) != g.LaunchTarget
                    // A launcher that tells no size (null) must not wipe the size the app measured itself.
                    || g.SizeBytes is { } told && (r.IsDBNull(5) ? null : (long?)r.GetInt64(5)) != told || !r.GetBoolean(6) || Str(r, 7) != g.DetectedAccount;
                var gameId = r.GetInt64(0);
                r.Close();
                WritePlaytime(gameId);
                // last_seen only moves on real changes, so a second identical sync writes nothing.
                if (!changed) continue;
                Exec(c, tx, """
                    UPDATE games SET scanned_title = $t, install_path = $p, exe_path = $e, launch_target = $l, size = COALESCE($z, size),
                        installed = 1, detected_account_id = $a, last_seen = $now WHERE id = $gid
                    """, ("$t", g.Title), ("$p", g.InstallPath), ("$e", g.ExePath), ("$l", g.LaunchTarget), ("$z", g.SizeBytes),
                    ("$a", g.DetectedAccount), ("$now", nowIso), ("$gid", gameId));
                updated++;
            }

            // Missing games: only when the scan really finished, otherwise change nothing.
            if (!result.Completed) continue;
            using var all = Cmd(c, tx, "SELECT id, source_id FROM games WHERE source = $s AND installed = 1", ("$s", source));
            using var ar = all.ExecuteReader();
            var missing = new List<long>();
            while (ar.Read()) if (!seen.Contains(ar.GetString(1))) missing.Add(ar.GetInt64(0));
            ar.Close();
            foreach (var id in missing) Exec(c, tx, "UPDATE games SET installed = 0 WHERE id = $id", ("$id", id));
            notInstalled += missing.Count;
        }

        // Manual games: "File missing" when the exe is gone. Never removed.
        using (var manual = Cmd(c, tx, "SELECT id, exe_path, installed FROM games WHERE source = $m", ("$m", SourceIds.Manual)))
        using (var mr = manual.ExecuteReader())
        {
            var flips = new List<(long, bool)>();
            while (mr.Read())
            {
                var exists = !mr.IsDBNull(1) && File.Exists(mr.GetString(1));
                if (exists != mr.GetBoolean(2)) flips.Add((mr.GetInt64(0), exists));
            }
            mr.Close();
            foreach (var (id, exists) in flips) Exec(c, tx, "UPDATE games SET installed = $i WHERE id = $id", ("$i", exists), ("$id", id));
        }

        tx.Commit();
        return new SyncSummary(added, updated, notInstalled, warnings);
    });
}
