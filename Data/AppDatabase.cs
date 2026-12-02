using FitSphere.Models;
using SQLite;

namespace FitSphere.Data;

/// <summary>Data layer: owns the SQLite connection and exposes small generic helpers.</summary>
public class AppDatabase
{
    SQLiteAsyncConnection _db;
    readonly SemaphoreSlim _gate = new(1, 1);
    bool _ready;

    public async Task EnsureAsync()
    {
        if (_ready) return;
        await _gate.WaitAsync();
        try
        {
            if (_ready) return;
            var path = System.IO.Path.Combine(FileSystem.AppDataDirectory, "fitsphere.db3");
            _db = new SQLiteAsyncConnection(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.SharedCache);
            await _db.CreateTablesAsync(CreateFlags.None,
                typeof(User), typeof(Exercise), typeof(WorkoutPlan), typeof(PlanExercise),
                typeof(WorkoutSession), typeof(SetLog), typeof(FoodEntry), typeof(WaterLog),
                typeof(BodyRecord), typeof(RestDay));
            if (await _db.Table<Exercise>().CountAsync() == 0)
                await _db.InsertAllAsync(SeedData.Exercises());

            // Earlier builds stored new rows with Id = 0 (each new row overwrote the previous one).
            // If any such rows exist, reset the user data once so everything starts clean.
            // The exercise library is kept.
            var userTables = new[] { "User", "WorkoutPlan", "PlanExercise", "WorkoutSession", "SetLog", "FoodEntry", "WaterLog", "BodyRecord", "RestDay" };
            int broken = 0;
            foreach (var t in userTables)
                broken += await _db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {t} WHERE Id = 0");
            if (broken > 0)
            {
                foreach (var t in userTables) await _db.ExecuteAsync($"DELETE FROM {t}");
                Preferences.Default.Remove("uid");
            }

            _ready = true;
        }
        finally { _gate.Release(); }
    }

    public async Task<List<T>> Query<T>(string sql, params object[] args) where T : new()
    {
        await EnsureAsync();
        return await _db.QueryAsync<T>(sql, args);
    }

    public Task<List<T>> ForUser<T>(int userId) where T : new() =>
        Query<T>($"SELECT * FROM {typeof(T).Name} WHERE UserId = ?", userId);

    public async Task<T> Get<T>(int id) where T : new()
    {
        var rows = await Query<T>($"SELECT * FROM {typeof(T).Name} WHERE Id = ?", id);
        return rows.FirstOrDefault();
    }

    /// <summary>
    /// Insert when Id == 0 (the database assigns a new Id), otherwise update the existing row.
    /// NOTE: InsertOrReplace must not be used for new rows: sqlite-net would store the Id as 0 and
    /// every new row would overwrite the previous one.
    /// </summary>
    public async Task Save<T>(T item)
    {
        await EnsureAsync();
        var idProp = item.GetType().GetProperty("Id");
        int id = idProp?.GetValue(item) is int v ? v : 0;
        if (id == 0)
        {
            await _db.InsertAsync(item);
        }
        else
        {
            int rows = await _db.UpdateAsync(item);
            if (rows == 0) await _db.InsertOrReplaceAsync(item);   // a row with that Id did not exist yet
        }
    }

    public async Task Delete<T>(T item)
    {
        await EnsureAsync();
        await _db.DeleteAsync(item);
    }

    public async Task Exec(string sql, params object[] args)
    {
        await EnsureAsync();
        await _db.ExecuteAsync(sql, args);
    }
}
