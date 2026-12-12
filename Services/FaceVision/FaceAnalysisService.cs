using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using NpgsqlTypes;

namespace yt.Services;

// Анализ лица для текущего клиента: берёт подготовленное фото, отправляет анализатору,
// проверяет результат и сохраняет отчёт. Отчёт — основа для будущего подбора стрижек.
public class FaceAnalysisService(NpgsqlDataSource db, AuthenticationStateProvider auth, PhotoService photos,
    IFaceAnalyzer analyzer, IMemoryCache cache)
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

    // Отчёт по текущему фото клиента (или null, если анализ ещё не выполнялся)
    public async Task<FaceAnalysisReport?> GetAsync()
    {
        var userId = await CurrentUserIdAsync();
        await using var cmd = db.CreateCommand(
            @"SELECT a.result_json
              FROM face_analyses a JOIN user_photos p ON p.id = a.photo_id
              WHERE p.user_id = @u
              ORDER BY p.created_at DESC LIMIT 1");
        cmd.Parameters.AddWithValue("u", userId);
        return await cmd.ExecuteScalarAsync() is string json
            ? JsonSerializer.Deserialize<FaceAnalysisReport>(json)
            : null;
    }

    public async Task<(FaceAnalysisReport? Report, string? Error)> AnalyzeAsync(CancellationToken ct = default)
    {
        var userId = await CurrentUserIdAsync();

        var photo = await photos.GetAsync();
        if (photo is null) return (null, "Сначала загрузите фото.");

        var counter = cache.GetOrCreate($"face-analysis:{userId}", e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            return new int[1];
        })!;
        if (counter[0] >= MaxPerHour) return (null, "Слишком много запросов на анализ. Попробуйте через час.");
        Interlocked.Increment(ref counter[0]);

        byte[] bytes;
        await using (var stream = await photos.OpenMainAsync())
        {
            if (stream is null) return (null, "Фото не найдено. Загрузите его снова.");
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }

        RawFaceAnalysis raw;
        try { raw = await analyzer.AnalyzeAsync(bytes, ct); }
        catch (FaceAnalysisException ex) { return (null, ex.Message); }

        var report = Evaluate(raw, analyzer.ModelName);

        try
        {
            await using var cmd = db.CreateCommand(
                @"INSERT INTO face_analyses (id, photo_id, user_id, status, face_shape, confidence, result_json, model, created_at)
                  VALUES (@id, @photo, @u, @status, @shape, @conf, @json, @model, @c)
                  ON CONFLICT (photo_id) DO UPDATE SET
                      status = EXCLUDED.status, face_shape = EXCLUDED.face_shape, confidence = EXCLUDED.confidence,
                      result_json = EXCLUDED.result_json, model = EXCLUDED.model, created_at = EXCLUDED.created_at");
            cmd.Parameters.AddWithValue("id", Guid.NewGuid());
            cmd.Parameters.AddWithValue("photo", photo.Id);
            cmd.Parameters.AddWithValue("u", userId);
            cmd.Parameters.AddWithValue("status", report.Status);
            cmd.Parameters.Add(new NpgsqlParameter("shape", NpgsqlDbType.Varchar) { Value = (object?)report.FaceShape ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("conf", NpgsqlDbType.Double)
            {
                Value = report.IsOk ? (object)report.ShapeConfidence : DBNull.Value
            });
            cmd.Parameters.Add(new NpgsqlParameter("json", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(report) });
            cmd.Parameters.AddWithValue("model", report.Model);
            cmd.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Timestamp) { Value = report.AnalyzedAt });
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return (null, "Фото было заменено во время анализа. Повторите анализ.");
        }

        return (report, null);
    }

    // Проверка и очистка ответа анализатора: отклоняем фото без лица или с несколькими лицами,
    // для остальных собираем советы по улучшению снимка
    static FaceAnalysisReport Evaluate(RawFaceAnalysis raw, string model)
    {
        var now = DateTime.Now;

        FaceAnalysisReport Rejected(string reason, int faces) => new(
            FaceAnalysisStatus.Rejected, reason, faces, null, 0, null, null, null, null, null, null, null, null,
            false, Array.Empty<string>(), model, now);

        if (!raw.FaceDetected || raw.FaceCount < 1)
            return Rejected("Лицо на фото не найдено. Загрузите портрет, где лицо хорошо видно.", 0);
        if (raw.FaceCount > 1)
            return Rejected("На фото несколько лиц. Загрузите фото, где только вы.", raw.FaceCount);

        var warnings = new List<string>();
        if (!raw.Frontal)
            warnings.Add("Голова повёрнута или наклонена. Лучше смотреть прямо в камеру.");
        foreach (var o in (raw.Obstructions ?? Array.Empty<string>()).Select(x => x?.Trim().ToLowerInvariant()).Distinct())
            if (o is not null && FaceLabels.Obstructions.TryGetValue(o, out var text)) warnings.Add(text);

        var confidence = double.IsNaN(raw.ShapeConfidence) ? 0 : Math.Clamp(raw.ShapeConfidence, 0, 1);
        var shape = FaceLabels.Norm(raw.FaceShape, FaceLabels.Shapes);
        if (shape is null)
            warnings.Add("Не удалось уверенно определить форму лица. Попробуйте более чёткое фото анфас.");
        else if (confidence < 0.6)
            warnings.Add("Форма лица определена с невысокой уверенностью. Для точности загрузите более чёткое фото анфас.");

        return new FaceAnalysisReport(
            FaceAnalysisStatus.Ok, null, 1, shape, confidence,
            FaceLabels.Norm(raw.Forehead, FaceLabels.Foreheads),
            FaceLabels.Norm(raw.Jawline, FaceLabels.Jawlines),
            FaceLabels.Norm(raw.HairLength, FaceLabels.HairLengths),
            FaceLabels.Norm(raw.HairTexture, FaceLabels.HairTextures),
            FaceLabels.Norm(raw.HairDensity, FaceLabels.HairDensities),
            FaceLabels.Norm(raw.HairColor, FaceLabels.HairColors),
            FaceLabels.Norm(raw.Hairline, FaceLabels.Hairlines),
            FaceLabels.Norm(raw.FacialHair, FaceLabels.FacialHairs),
            raw.Glasses, warnings.ToArray(), model, now);
    }
}
