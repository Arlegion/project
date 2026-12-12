namespace yt.Services;

// Одна рекомендованная стрижка. Названия и тексты на русском, их формирует ИИ по фото клиента.
// Length: very_short / short / medium / long (может быть пустой), Maintenance: 1 — минимум ухода, 3 — ежедневная укладка.
public record AiHairstyle(string Name, string Description, string Length, int Maintenance, int Match,
    string[] Reasons, string[] Cautions, string StylingTip, string AskBarber, string Trend);

// Подборка стрижек. FromKnowledgeBase = true, если ИИ был недоступен и показана запасная подборка по базе знаний салона.
public record AiAdvice(List<AiHairstyle> Items, HairstylePreferences Prefs, string Model, DateTime CreatedAt,
    bool FromKnowledgeBase = false, string? Notice = null);

// Подбор стрижек искусственным интеллектом по фото клиента. Список стрижек ИИ не берёт из готовой базы,
// а предлагает сам по тому, что видит на фото.
public interface IHairstyleAdvisor
{
    string ModelName { get; }

    Task<List<AiHairstyle>> AdviseAsync(byte[] jpeg, FaceAnalysisReport report, HairstylePreferences prefs,
        CancellationToken ct = default);
}
