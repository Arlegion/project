namespace yt.Services;

public static class FaceAnalysisStatus
{
    public const string Ok = "ok";
    public const string Rejected = "rejected";
}

// Сырой ответ анализатора (как он видит фото). Значения «unknown» означают, что определить не удалось.
public class RawFaceAnalysis
{
    public bool FaceDetected { get; set; }
    public int FaceCount { get; set; }
    public bool Frontal { get; set; } = true;
    public string FaceShape { get; set; } = "unknown";
    public double ShapeConfidence { get; set; }
    public string Forehead { get; set; } = "unknown";
    public string Jawline { get; set; } = "unknown";
    public string HairLength { get; set; } = "unknown";
    public string HairTexture { get; set; } = "unknown";
    public string HairDensity { get; set; } = "unknown";
    public string HairColor { get; set; } = "unknown";
    public string Hairline { get; set; } = "unknown";
    public string FacialHair { get; set; } = "unknown";
    public bool Glasses { get; set; }
    public string[] Obstructions { get; set; } = Array.Empty<string>();
}

// Итог анализа лица: хранится в базе и показывается клиенту.
// Это входные данные для будущего подбора стрижек.
public record FaceAnalysisReport(
    string Status,
    string? RejectReason,
    int FaceCount,
    string? FaceShape,
    double ShapeConfidence,
    string? Forehead,
    string? Jawline,
    string? HairLength,
    string? HairTexture,
    string? HairDensity,
    string? HairColor,
    string? Hairline,
    string? FacialHair,
    bool Glasses,
    string[] Warnings,
    string Model,
    DateTime AnalyzedAt)
{
    public bool IsOk => Status == FaceAnalysisStatus.Ok;
}

// Русские названия значений для отображения клиенту
public static class FaceLabels
{
    public static readonly IReadOnlyDictionary<string, string> Shapes = new Dictionary<string, string>
    {
        ["oval"] = "Овальная",
        ["round"] = "Круглая",
        ["square"] = "Квадратная",
        ["rectangular"] = "Прямоугольная (вытянутая)",
        ["heart"] = "Сердцевидная",
        ["diamond"] = "Ромбовидная",
        ["triangle"] = "Треугольная (грушевидная)"
    };

    static readonly IReadOnlyDictionary<string, string> ShapeHints = new Dictionary<string, string>
    {
        ["oval"] = "Сбалансированные пропорции: подходит большинство стрижек.",
        ["round"] = "Ширина близка к длине, линии мягкие.",
        ["square"] = "Широкие лоб и челюсть, выраженные углы.",
        ["rectangular"] = "Лицо заметно длиннее, чем шире.",
        ["heart"] = "Широкий лоб и более узкий подбородок.",
        ["diamond"] = "Скулы шире лба и челюсти.",
        ["triangle"] = "Челюсть шире лба."
    };

    public static readonly IReadOnlyDictionary<string, string> Foreheads = new Dictionary<string, string>
    { ["low"] = "Низкий", ["medium"] = "Средний", ["high"] = "Высокий" };

    public static readonly IReadOnlyDictionary<string, string> Jawlines = new Dictionary<string, string>
    { ["narrow"] = "Узкая", ["average"] = "Средняя", ["wide"] = "Широкая" };

    public static readonly IReadOnlyDictionary<string, string> HairLengths = new Dictionary<string, string>
    {
        ["bald"] = "Нет волос / бритая голова", ["very_short"] = "Очень короткие", ["short"] = "Короткие",
        ["medium"] = "Средние", ["long"] = "Длинные"
    };

    public static readonly IReadOnlyDictionary<string, string> HairTextures = new Dictionary<string, string>
    { ["straight"] = "Прямые", ["wavy"] = "Волнистые", ["curly"] = "Кудрявые", ["coily"] = "Тугие кудри" };

    public static readonly IReadOnlyDictionary<string, string> HairDensities = new Dictionary<string, string>
    { ["thin"] = "Тонкие или редкие", ["medium"] = "Средней густоты", ["thick"] = "Густые" };

    public static readonly IReadOnlyDictionary<string, string> HairColors = new Dictionary<string, string>
    {
        ["black"] = "Чёрные", ["dark_brown"] = "Тёмно-каштановые", ["brown"] = "Каштановые", ["light_brown"] = "Русые",
        ["blond"] = "Светлые (блонд)", ["red"] = "Рыжие", ["gray"] = "С сединой", ["white"] = "Седые",
        ["dyed"] = "Окрашены в яркий цвет"
    };

    public static readonly IReadOnlyDictionary<string, string> Hairlines = new Dictionary<string, string>
    { ["straight"] = "Ровная", ["rounded"] = "Округлая", ["receding"] = "С залысинами" };

    public static readonly IReadOnlyDictionary<string, string> FacialHairs = new Dictionary<string, string>
    { ["none"] = "Нет", ["stubble"] = "Щетина", ["mustache"] = "Усы", ["beard"] = "Борода" };

    public static readonly IReadOnlyDictionary<string, string> Obstructions = new Dictionary<string, string>
    {
        ["hair_over_face"] = "Волосы закрывают часть лица. Уберите их назад, так форму лица определить точнее.",
        ["hat"] = "Головной убор скрывает причёску. Лучше снять его.",
        ["sunglasses"] = "Тёмные очки скрывают область глаз.",
        ["mask"] = "Маска закрывает нижнюю часть лица.",
        ["hand"] = "Руки закрывают часть лица.",
        ["other"] = "Часть лица закрыта посторонним предметом."
    };

    public static string Label(IReadOnlyDictionary<string, string> dict, string? key)
        => key is not null && dict.TryGetValue(key, out var v) ? v : "—";

    public static string ShapeHint(string? key)
        => key is not null && ShapeHints.TryGetValue(key, out var v) ? v : "";

    // Значение из известного набора или null (например, для «unknown» и неожиданных ответов)
    public static string? Norm(string? value, IReadOnlyDictionary<string, string> allowed)
    {
        var key = value?.Trim().ToLowerInvariant();
        return key is not null && allowed.ContainsKey(key) ? key : null;
    }
}
