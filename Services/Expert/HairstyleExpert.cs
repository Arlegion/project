namespace yt.Services;

// Пожелания клиента. Для кого подбираем и желаемая длина задаёт сам клиент, по фото это не определяется.
// Audience: any / men / women. LengthWish: any / short / medium / long.
// Style: any / alt (неформальные: вулф-кат, маллет, шэг, рваный кроп и т.п.) / classic (повседневные).
public record HairstylePreferences(string Audience = "any", string LengthWish = "any", bool LowCare = false, string Style = "any");

// Рекомендация: стрижка, оценка совпадения 0–100, место в топе, доводы «за» и «что учесть»
public record HairstyleMatch(Hairstyle Style, int Score, int Rank, string[] Reasons, string[] Cautions);

// Подписи для показа клиенту
public static class HairstyleLabels
{
    public static string Length(string length) => length switch
    {
        "very_short" => "очень короткая",
        "short" => "короткая",
        "medium" => "средняя",
        "long" => "длинная",
        _ => length
    };

    public static string Maintenance(int level) => level switch
    {
        1 => "минимальный",
        2 => "умеренный",
        _ => "ежедневная укладка"
    };
}

// Экспертная система подбора стрижек. Работает по базе знаний (HairstyleKnowledgeBase):
// по каждой стрижке оценивает, насколько она подходит клиенту, и объясняет свою оценку.
//
// Оценка (0–100) складывается из пяти частей:
//   40% форма лица (с учётом уверенности анализа), 20% структура волос, 10% густота,
//   15% особенности (лоб, челюсть, линия роста волос, борода), 15% практичность
//   (достижимость длины, пожелания клиента, уход).
// При равной оценке выше стоят стрижки, которые сейчас в тренде (поле Trend в базе знаний).
// Результат полностью объясним: для каждой стрижки сохраняются сработавшие правила.
public class HairstyleExpert
{
    const double WeightShape = 0.40, WeightTexture = 0.20, WeightDensity = 0.10, WeightFeatures = 0.15, WeightPractical = 0.15;
    const int MaxPerLengthGroup = 3;   // в топе без пожеланий не больше трёх стрижек одной длины

    static readonly IReadOnlyDictionary<string, string> TextureNames = new Dictionary<string, string>
    {
        ["straight"] = "прямые", ["wavy"] = "волнистые", ["curly"] = "кудрявые", ["coily"] = "тугие кудри"
    };

    static readonly IReadOnlyDictionary<string, string> DensityNames = new Dictionary<string, string>
    {
        ["thin"] = "тонкие или редкие", ["medium"] = "средней густоты", ["thick"] = "густые"
    };

    public IReadOnlyList<HairstyleMatch> Recommend(FaceAnalysisReport report, HairstylePreferences prefs, int top = 5)
    {
        if (!report.IsOk) return Array.Empty<HairstyleMatch>();

        var scored = new List<(Hairstyle Style, int Score, string[] Reasons, string[] Cautions)>();
        foreach (var style in HairstyleKnowledgeBase.Hairstyles)
        {
            if (!AudienceFits(prefs.Audience, style.Audience)) continue;
            if (!WishFits(prefs.LengthWish, style.Length)) continue;
            if (prefs.Style != "any" && prefs.Style != style.Style) continue;
            scored.Add(Evaluate(style, report, prefs));
        }

        var ordered = scored
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Style.Trend.Length > 0)
            .ThenBy(x => x.Style.Name, StringComparer.Ordinal)
            .ToList();

        var chosen = new List<(Hairstyle Style, int Score, string[] Reasons, string[] Cautions)>();
        if (prefs.LengthWish == "any")
        {
            // Разнообразие: сначала берём не больше трёх стрижек каждой длины, остальные добираем по оценке
            var perLength = new Dictionary<string, int>();
            var skipped = new List<(Hairstyle Style, int Score, string[] Reasons, string[] Cautions)>();
            foreach (var item in ordered)
            {
                if (chosen.Count >= top) break;
                perLength.TryGetValue(item.Style.Length, out var count);
                if (count < MaxPerLengthGroup)
                {
                    chosen.Add(item);
                    perLength[item.Style.Length] = count + 1;
                }
                else skipped.Add(item);
            }
            foreach (var item in skipped)
            {
                if (chosen.Count >= top) break;
                chosen.Add(item);
            }
            chosen = chosen
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Style.Trend.Length > 0)
                .ThenBy(x => x.Style.Name, StringComparer.Ordinal)
                .ToList();
        }
        else chosen = ordered.Take(top).ToList();

        return chosen
            .Select((x, i) => new HairstyleMatch(x.Style, x.Score, i + 1, x.Reasons, x.Cautions))
            .ToList();
    }

    static bool AudienceFits(string wanted, string styleAudience) =>
        wanted switch
        {
            "men" => styleAudience != "women",
            "women" => styleAudience != "men",
            _ => true
        };

    static bool WishFits(string wish, string length) =>
        wish switch
        {
            "short" => length is "very_short" or "short",
            "medium" => length == "medium",
            "long" => length == "long",
            _ => true
        };

    static int LengthRank(string? length) => length switch
    {
        "bald" or "very_short" => 0,
        "short" => 1,
        "medium" => 2,
        "long" => 3,
        _ => -1
    };

    static double Clamp(double x) => Math.Clamp(x, 0.0, 1.0);

    static (Hairstyle Style, int Score, string[] Reasons, string[] Cautions) Evaluate(
        Hairstyle h, FaceAnalysisReport r, HairstylePreferences prefs)
    {
        var reasons = new List<(double Weight, string Text)>();
        var cautions = new List<(double Weight, string Text)>();
        void Add(double weight, string text)
        {
            if (weight > 0) reasons.Add((weight, text));
            else cautions.Add((-weight, text));
        }

        // 1. Форма лица и особенности по правилам базы знаний
        var shape = r.FaceShape;
        var confidence = shape is null ? 0 : r.ShapeConfidence;
        double shapeSum = 0, featureSum = 0;

        if (shape == "oval")
        {
            shapeSum += 1;
            Add(1, "Овальное лицо сбалансировано: подходит большинство стрижек.");
        }

        foreach (var rule in HairstyleKnowledgeBase.Rules)
        {
            if (!h.Tags.Contains(rule.Tag)) continue;
            var value = rule.Factor switch
            {
                "shape" => shape,
                "forehead" => r.Forehead,
                "jawline" => r.Jawline,
                "hairline" => r.Hairline,
                "facial_hair" => r.FacialHair,
                _ => null
            };
            if (value != rule.Value) continue;

            if (rule.Factor == "shape") shapeSum += rule.Weight;
            else featureSum += rule.Weight;
            Add(rule.Weight, rule.Text);
        }

        // Залысины: очень короткая длина делает их менее заметными
        if (r.Hairline == "receding")
        {
            if (h.Length == "very_short")
            {
                featureSum += 1;
                Add(1, "Очень короткая длина делает залысины менее заметными.");
            }
            else if (h.Length == "short")
            {
                featureSum += 0.5;
                Add(0.5, "Короткая длина делает залысины менее заметными.");
            }
        }

        // Чем ниже уверенность анализа, тем меньше форма лица влияет на оценку
        var shapeComponent = Clamp(0.5 + shapeSum / 6);
        shapeComponent = confidence * shapeComponent + (1 - confidence) * 0.5;
        var featureComponent = Clamp(0.5 + featureSum / 4);

        // 2. Структура волос
        double textureSum = 0;
        if (r.HairTexture is { } texture && TextureNames.TryGetValue(texture, out var textureName))
        {
            if (h.BestTextures.Contains(texture))
            {
                textureSum += 1.5;
                Add(1.5, $"Структура волос ({textureName}) хорошо подходит для этой стрижки.");
            }
            if (h.PoorTextures.Contains(texture))
            {
                textureSum -= 2;
                Add(-2, $"Для волос с такой структурой ({textureName}) стрижка потребует больше укладки и хуже держит форму.");
            }
        }
        var textureComponent = Clamp(0.5 + textureSum / 4);

        // 3. Густота волос
        double densitySum = 0;
        if (r.HairDensity is { } density && DensityNames.TryGetValue(density, out var densityName))
        {
            if (h.BestDensities.Contains(density))
            {
                densitySum += 1;
                Add(1, $"Густота волос ({densityName}) подходит для этой стрижки.");
            }
            if (h.PoorDensities.Contains(density))
            {
                densitySum -= 1.5;
                Add(-1.5, $"При такой густоте ({densityName}) стрижка может выглядеть менее выигрышно.");
            }
        }
        var densityComponent = Clamp(0.5 + densitySum / 3);

        // 4. Практичность: длина, пожелания, уход
        var practical = 0.7;
        var current = LengthRank(r.HairLength);
        var target = LengthRank(h.Length);
        if (current >= 0 && target > current)
        {
            var gap = target - current;
            practical -= 0.25 * gap;
            Add(-(0.5 * gap), "Сейчас волосы короче: чтобы получить такую длину, их нужно отрастить.");
        }
        else if (current >= 0 && current - target >= 3)
        {
            Add(-0.5, "Это заметная смена образа: волосы придётся сильно укоротить.");
        }
        else if (current >= 0 && target == current)
        {
            practical += 0.05;
            Add(0.3, "Сохраняет вашу текущую длину: не нужно отращивать или сильно стричь.");
        }

        if (prefs.LengthWish != "any")
        {
            practical += 0.2;
            Add(0.5, "Совпадает с желаемой длиной.");
        }

        if (prefs.LowCare)
        {
            if (h.Maintenance == 3)
            {
                practical -= 0.2;
                Add(-1, "Требует ежедневной укладки.");
            }
            else if (h.Maintenance == 2) practical -= 0.08;
            else
            {
                practical += 0.1;
                Add(0.5, "Простая в уходе стрижка.");
            }
        }
        practical = Clamp(practical);

        if (r.Glasses && h.Tags.Contains("fringe"))
            Add(-0.3, "Если носите очки, чёлку лучше делать лёгкой и подбирать оправу вместе с мастером.");

        var score = (int)Math.Round(100 * (WeightShape * shapeComponent + WeightTexture * textureComponent
            + WeightDensity * densityComponent + WeightFeatures * featureComponent + WeightPractical * practical));

        return (h, score,
            reasons.OrderByDescending(x => x.Weight).Take(3).Select(x => x.Text).ToArray(),
            cautions.OrderByDescending(x => x.Weight).Take(3).Select(x => x.Text).ToArray());
    }
}
