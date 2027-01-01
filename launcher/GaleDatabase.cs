using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Duo;

internal sealed record GaleProfile(long Id, string Path, string Mods);
internal sealed record GaleEnvironment(string Data, string? GamePath, string? Platform);

internal sealed class GaleDatabase : IDisposable
{
    private nint db;
    internal GaleDatabase(string path, bool readOnly = false)
    {
        var result = Native.Open(path, out db, readOnly ? 1 : 2, 0); // Never create a database.
        if (result != 0)
        {
            Dispose();
            throw new IOException("Не удалось открыть базу профилей Gale.");
        }
        try
        {
            Check(Native.BusyTimeout(db, 3_000));
            if (Query("PRAGMA user_version")?.First() != "11")
                throw new IOException("Эта версия базы Gale не поддерживается. Нужен Gale 1.24.0.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal GaleEnvironment Environment(string fallback)
    {
        var raw = Query("SELECT data FROM prefs WHERE id = 1")?.First();
        if (raw is null) return new(fallback, null, null);
        var prefs = JsonNode.Parse(raw);
        var data = prefs?["dataDir"]?.GetValue<string>() ?? fallback;
        var game = prefs?["gamePrefs"]?["valheim"];
        return new(data, game?["dirOverride"]?.GetValue<string>(), game?["platform"]?.ToString());
    }

    internal GaleProfile? Profile(string name)
    {
        var row = Query("SELECT CAST(id AS TEXT), path, mods FROM profiles " +
            "WHERE game_slug = 'valheim' AND name = ? COLLATE NOCASE", name);
        return row is null ? null : new(long.Parse(row[0]), row[1], row[2]);
    }

    internal (string[] Names, string? Active) Profiles()
    {
        var row = Query("SELECT json_group_array(name), " +
            "(SELECT p.name FROM managed_games g JOIN profiles p ON p.id=g.active_profile_id WHERE g.slug='valheim') " +
            "FROM (SELECT name FROM profiles WHERE game_slug='valheim' ORDER BY name COLLATE NOCASE)")!;
        return (JsonSerializer.Deserialize<string[]>(row[0]) ?? [], row[1].Length > 0 ? row[1] : null);
    }

    internal void UpdateProfile(string name, string path, string mods, long? id, string? testSave)
    {
        if (id is null)
            Query("INSERT INTO profiles (name,path,game_slug,mods,custom_args,custom_args_enabled) " +
                "VALUES (?,?,'valheim',?,?,?)", name, path, mods,
                testSave is null ? "" : $"-savedir \"{testSave}\"", testSave is null ? "0" : "1");
        else
            Query("UPDATE profiles SET mods=? WHERE id=? AND game_slug='valheim' AND name=? AND path=?",
                mods, id.Value.ToString(), name, path);
    }

    internal void DeleteProfile(string name, string path)
    {
        // Gale cannot use a deleted active profile. Recovery only deletes a newly inserted
        // row while Gale has not yet been asked to activate it.
        Query("DELETE FROM profiles WHERE game_slug='valheim' AND name=? AND path=? " +
            "AND id NOT IN (SELECT active_profile_id FROM managed_games WHERE slug='valheim')", name, path);
        if (Profile(name) is not null) throw new IOException("Не удалось восстановить запись тестового профиля Gale.");
    }

    internal void Transaction(Action change)
    {
        Query("BEGIN IMMEDIATE");
        try
        {
            change();
            Query("COMMIT");
        }
        catch
        {
            Query("ROLLBACK");
            throw;
        }
    }

    internal static string Mods(Manifest manifest, string path)
    {
        var mods = new JsonArray();
        foreach (var package in manifest.Packages)
        {
            var mod = JsonNode.Parse(package.Gale.GetRawText())!.AsObject();
            if (mod["icon"] is JsonNode icon)
                mod["icon"] = Storage.Under(path, icon.GetValue<string>());
            mods.Add(mod);
        }
        return mods.ToJsonString();
    }

    internal static bool Matches(string actual, string expected)
    {
        var entries = JsonNode.Parse(actual)!.AsArray();
        var desired = JsonNode.Parse(expected)!.AsArray();
        if (entries.Count != desired.Count) return false;
        return entries.Zip(desired).All(pair => new[]
        {
            "enabled", "fullName", "versionUuid", "packageUuid", "backend", "name", "version", "uuid", "icon"
        }.All(key => JsonNode.DeepEquals(pair.First?[key], pair.Second?[key])));
    }

    private string[]? Query(string sql, params string[] args)
    {
        Check(Native.Prepare(db, sql, -1, out var statement, 0));
        try
        {
            for (var index = 0; index < args.Length; index++)
                Check(Native.BindText(statement, index + 1, args[index], -1, -1));
            var result = Native.Step(statement);
            if (result == 101) return null; // SQLITE_DONE
            if (result != 100) Check(result); // SQLITE_ROW
            var count = Native.ColumnCount(statement);
            var row = new string[count];
            for (var index = 0; index < count; index++)
                row[index] = Marshal.PtrToStringUTF8(Native.ColumnText(statement, index)) ?? "";
            if (Native.Step(statement) != 101)
                throw new IOException("В базе Gale есть неоднозначная запись профиля.");
            return row;
        }
        finally { Native.Finalize(statement); }
    }

    private void Check(int result)
    {
        if (result != 0)
            throw new IOException($"Не удалось обновить профиль Gale ({result}). " +
                Marshal.PtrToStringUTF8(Native.Error(db)));
    }

    public void Dispose()
    {
        if (db == 0) return;
        Native.Close(db);
        db = 0;
    }

    private static class Native
    {
        private const string Library = "winsqlite3.dll";
        [DllImport(Library, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
        [DllImport(Library, EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int BusyTimeout(nint db, int milliseconds);
        [DllImport(Library, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Prepare(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
            int length, out nint statement, nint tail);
        [DllImport(Library, EntryPoint = "sqlite3_bind_text", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int BindText(nint statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string text,
            int length, nint destructor);
        [DllImport(Library, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Step(nint statement);
        [DllImport(Library, EntryPoint = "sqlite3_column_count", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int ColumnCount(nint statement);
        [DllImport(Library, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
        internal static extern nint ColumnText(nint statement, int column);
        [DllImport(Library, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Finalize(nint statement);
        [DllImport(Library, EntryPoint = "sqlite3_errmsg", CallingConvention = CallingConvention.Cdecl)]
        internal static extern nint Error(nint db);
        [DllImport(Library, EntryPoint = "sqlite3_close", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Close(nint db);
    }
}
