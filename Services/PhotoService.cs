using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Npgsql;
using NpgsqlTypes;

namespace yt.Services;

public record UserPhoto(Guid Id, string? OriginalName, int Width, int Height, int SizeBytes, DateTime CreatedAt,
    double? Brightness, double? Sharpness, string[] Warnings);

// Фото клиента для подбора причёски. У клиента одно актуальное фото: новая загрузка заменяет прежнее.
// Работает только с фото текущего вошедшего клиента.
// Основа для будущего ИИ-модуля: OpenMainAsync отдаёт подготовленный снимок для анализа.
public class PhotoService(NpgsqlDataSource db, AuthenticationStateProvider auth, PhotoProcessor processor, PhotoStore store)
{
    async Task<long> CurrentUserIdAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole("User") ||
            !long.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id))
            throw new UnauthorizedAccessException("Только для клиента");
        return id;
    }

    // Текущее фото клиента (или null, если ещё не загружал)
    public async Task<UserPhoto?> GetAsync()
    {
        var userId = await CurrentUserIdAsync();
        await using var cmd = db.CreateCommand(
            @"SELECT id, original_name, width, height, size_bytes, created_at, brightness, sharpness, warnings
              FROM user_photos WHERE user_id = @u ORDER BY created_at DESC LIMIT 1");
        cmd.Parameters.AddWithValue("u", userId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new UserPhoto(
            r.GetGuid(0),
            r.IsDBNull(1) ? null : r.GetString(1),
            r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetDateTime(5),
            r.IsDBNull(6) ? null : r.GetDouble(6),
            r.IsDBNull(7) ? null : r.GetDouble(7),
            r.IsDBNull(8) || r.GetString(8).Length == 0
                ? Array.Empty<string>()
                : r.GetString(8).Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    public async Task<(UserPhoto? Photo, string? Error)> UploadAsync(Stream input, string? originalName, CancellationToken ct = default)
    {
        var userId = await CurrentUserIdAsync();

        byte[] bytes;
        try
        {
            using var ms = new MemoryStream();
            await input.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }
        catch (IOException)
        {
            return (null, $"Файл больше {PhotoProcessor.MaxUploadBytes / 1024 / 1024} МБ.");
        }
        if (bytes.Length == 0) return (null, "Файл пустой.");

        var (processed, error) = await processor.ProcessAsync(bytes, ct);
        if (processed is null) return (null, error);

        // Тот же файл повторно загружать незачем
        var oldIds = new List<Guid>();
        await using (var get = db.CreateCommand("SELECT id, sha256 FROM user_photos WHERE user_id = @u"))
        {
            get.Parameters.AddWithValue("u", userId);
            await using var r = await get.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                if (r.GetString(1) == processed.Sha256) return (null, "Это фото уже загружено.");
                oldIds.Add(r.GetGuid(0));
            }
        }

        var id = Guid.NewGuid();
        var name = CleanName(originalName);
        var warnings = string.Join("\n", processed.Quality.Warnings);
        var created = DateTime.Now;

        await store.SaveAsync(userId, id, processed.Main, processed.Thumb, ct);
        try
        {
            await using var ins = db.CreateCommand(
                @"INSERT INTO user_photos
                    (id, user_id, original_name, width, height, size_bytes, sha256, brightness, sharpness, warnings, created_at)
                  VALUES (@id, @u, @n, @w, @h, @s, @sha, @b, @sh, @wr, @c)");
            ins.Parameters.AddWithValue("id", id);
            ins.Parameters.AddWithValue("u", userId);
            ins.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.Varchar) { Value = (object?)name ?? DBNull.Value });
            ins.Parameters.AddWithValue("w", processed.Width);
            ins.Parameters.AddWithValue("h", processed.Height);
            ins.Parameters.AddWithValue("s", processed.Main.Length);
            ins.Parameters.AddWithValue("sha", processed.Sha256);
            ins.Parameters.AddWithValue("b", processed.Quality.Brightness);
            ins.Parameters.AddWithValue("sh", processed.Quality.Sharpness);
            ins.Parameters.Add(new NpgsqlParameter("wr", NpgsqlDbType.Text) { Value = warnings });
            ins.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Timestamp) { Value = created });
            await ins.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            store.Delete(userId, id);
            return (null, "Это фото уже загружено.");
        }
        catch
        {
            store.Delete(userId, id);
            throw;
        }

        // Новое фото заменяет прежнее
        if (oldIds.Count > 0)
        {
            await using var del = db.CreateCommand("DELETE FROM user_photos WHERE user_id = @u AND id <> @id");
            del.Parameters.AddWithValue("u", userId);
            del.Parameters.AddWithValue("id", id);
            await del.ExecuteNonQueryAsync(ct);
            foreach (var old in oldIds) store.Delete(userId, old);
        }

        return (new UserPhoto(id, name, processed.Width, processed.Height, processed.Main.Length, created,
            processed.Quality.Brightness, processed.Quality.Sharpness, processed.Quality.Warnings.ToArray()), null);
    }

    public async Task<bool> DeleteAsync()
    {
        var userId = await CurrentUserIdAsync();
        var ids = new List<Guid>();
        await using (var cmd = db.CreateCommand("DELETE FROM user_photos WHERE user_id = @u RETURNING id"))
        {
            cmd.Parameters.AddWithValue("u", userId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) ids.Add(r.GetGuid(0));
        }
        foreach (var id in ids) store.Delete(userId, id);
        return ids.Count > 0;
    }

    // Подготовленное фото (JPEG, до 1600 px) текущего клиента. Сюда подключится ИИ-подбор причёски.
    public async Task<Stream?> OpenMainAsync()
    {
        var current = await GetAsync();
        if (current is null) return null;
        return store.OpenRead(await CurrentUserIdAsync(), current.Id, false);
    }

    static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var clean = new string(Path.GetFileName(name).Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length > 255) clean = clean[..255];
        return clean.Length == 0 ? null : clean;
    }
}
