using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using NpgsqlTypes;

namespace yt.Services;

// Подбор стрижек для текущего клиента: фото и результат анализа лица отправляются ИИ,
// ответ сохраняется. Если ИИ недоступен, показывается запасная подборка по базе знаний салона.
public class HairstyleAdviceService(NpgsqlDataSource db, AuthenticationStateProvider auth, PhotoService photos,
    FaceAnalysisService faces, IHairstyleAdvisor advisor, HairstyleExpert expert, IMemoryCache cache)
{
    public const int MaxPerHour = 5;   // защита от лишних платных запросов

    async Task<long> CurrentUserIdAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole("User") ||
            !long.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id))
            throw new UnauthorizedAccessException("Только для клиента");
        return id;
    }

    // Последняя сохранённая подборка по текущему фото (или null)
    public async Task<AiAdvice?> GetAsync()
    {
        var userId = await CurrentUserIdAsync();
        await using var cmd = db.CreateCommand(
            @"SELECT a.result_json
              FROM hairstyle_advice a JOIN user_photos p ON p.id = a.photo_id
              WHERE p.user_id = @u
              ORDER BY p.created_at DESC LIMIT 1");
        cmd.Parameters.AddWithValue("u", userId);
        return await cmd.ExecuteScalarAsync() is string json ? JsonSerializer.Deserialize<AiAdvice>(json) : null;
    }

    public async Task<(AiAdvice? Advice, string? Error)> AdviseAsync(HairstylePreferences prefs, CancellationToken ct = default)
    {
        var userId = await CurrentUserIdAsync();

        var photo = await photos.GetAsync();
        if (photo is null) return (null, "Сначала загрузите фото.");

        var report = await faces.GetAsync();
        if (report is null || !report.IsOk) return (null, "Сначала выполните анализ лица.");

        var counter = cache.GetOrCreate($"hairstyle-advice:{userId}", e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            return new int[1];
        })!;
        if (counter[0] >= MaxPerHour) return (null, "Слишком много запросов на подбор. Попробуйте через час.");
        Interlocked.Increment(ref counter[0]);

        byte[] bytes;
        await using (var stream = await photos.OpenMainAsync())
        {
            if (stream is null) return (null, "Фото не найдено. Загрузите его снова.");
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }

        AiAdvice advice;
        try
        {
            var items = await advisor.AdviseAsync(bytes, report, prefs, ct);
            advice = new AiAdvice(items, prefs, advisor.ModelName, DateTime.Now);
        }
        catch (FaceAnalysisException ex)
        {
            // ИИ недоступен: запасной вариант — подборка по базе знаний салона (не сохраняется)
            return (FromKnowledgeBase(report, prefs, ex.Message), null);
        }

        try
        {
            await using var cmd = db.CreateCommand(
                @"INSERT INTO hairstyle_advice (photo_id, user_id, result_json, model, created_at)
                  VALUES (@photo, @u, @json, @model, @c)
                  ON CONFLICT (photo_id) DO UPDATE SET
                      result_json = EXCLUDED.result_json, model = EXCLUDED.model, created_at = EXCLUDED.created_at");
            cmd.Parameters.AddWithValue("photo", photo.Id);
            cmd.Parameters.AddWithValue("u", userId);
            cmd.Parameters.Add(new NpgsqlParameter("json", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(advice) });
            cmd.Parameters.AddWithValue("model", advice.Model);
            cmd.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Timestamp) { Value = advice.CreatedAt });
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return (null, "Фото было заменено во время подбора. Повторите подбор.");
        }

        return (advice, null);
    }

    // Запасная подборка по базе знаний салона
    AiAdvice FromKnowledgeBase(FaceAnalysisReport report, HairstylePreferences prefs, string reason)
    {
        var items = expert.Recommend(report, prefs)
            .Select(m => new AiHairstyle(m.Style.Name, m.Style.Description, m.Style.Length, m.Style.Maintenance, m.Score,
                m.Reasons, m.Cautions, "", "", m.Style.Trend))
            .ToList();
        return new AiAdvice(items, prefs, "knowledge-base", DateTime.Now, true,
            $"ИИ сейчас недоступен ({reason.TrimEnd('.')}). Показана подборка по базе знаний салона.");
    }
}
