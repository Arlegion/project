using System.Text;
using System.Text.Json;

namespace yt.Services;

// Подбор стрижек моделью Qwen-VL: ИИ смотрит на фото и сам предлагает топ-5 стрижек
public class QwenHairstyleAdvisor(QwenClient client) : IHairstyleAdvisor
{
    const int MaxItems = 5;
    static readonly string[] Lengths = { "very_short", "short", "medium", "long" };

    public string ModelName => client.ModelName;

    public async Task<List<AiHairstyle>> AdviseAsync(byte[] jpeg, FaceAnalysisReport report, HairstylePreferences prefs,
        CancellationToken ct = default)
    {
        var json = await client.ChatJsonAsync(SystemPrompt, BuildRequest(report, prefs), jpeg, 2200, 0.4, ct);

        AdviceDto? dto;
        try { dto = JsonSerializer.Deserialize<AdviceDto>(json, QwenClient.JsonOptions); }
        catch (JsonException ex)
        {
            throw new FaceAnalysisException("Не удалось разобрать подборку ИИ. Попробуйте ещё раз.", ex);
        }

        var items = (dto?.Haircuts ?? new List<HaircutDto>())
            .Where(h => !string.IsNullOrWhiteSpace(h.Name))
            .Select(Map)
            .OrderByDescending(h => h.Match)
            .Take(MaxItems)
            .ToList();

        if (items.Count == 0)
            throw new FaceAnalysisException("ИИ не смог подобрать стрижки по этому фото. Попробуйте другое фото.");
        return items;
    }

    // Проверка и очистка ответа модели: ограничиваем длину текстов и значения чисел
    static AiHairstyle Map(HaircutDto h)
    {
        var length = (h.Length ?? "").Trim().ToLowerInvariant();
        return new AiHairstyle(
            Clip(h.Name, 80),
            Clip(h.Description, 300),
            Lengths.Contains(length) ? length : "",
            (int)Math.Clamp(Math.Round(h.Maintenance), 1, 3),
            (int)Math.Round(Math.Clamp(h.Match, 0, 100)),
            Clean(h.Reasons, 3),
            Clean(h.Cautions, 2),
            Clip(h.StylingTip, 250),
            Clip(h.AskBarber, 250),
            Clip(h.Trend, 120));
    }

    static string Clip(string? text, int max)
    {
        var t = (text ?? "").Trim();
        return t.Length <= max ? t : t[..max].TrimEnd() + "…";
    }

    static string[] Clean(string[]? items, int take) =>
        (items ?? Array.Empty<string>())
            .Select(x => Clip(x, 220))
            .Where(x => x.Length > 0)
            .Take(take)
            .ToArray();

    // Факты о клиенте (по результатам анализа лица) и его пожелания
    static string BuildRequest(FaceAnalysisReport r, HairstylePreferences p)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Recommend the 5 best haircuts for the person in the photo and return the JSON object.");
        sb.AppendLine();
        sb.AppendLine("Facts from a previous analysis of this photo (they may be imperfect, trust the photo first):");
        void Fact(string label, string? value) { if (!string.IsNullOrEmpty(value)) sb.AppendLine($"- {label}: {value}"); }
        Fact("face_shape", r.FaceShape);
        Fact("forehead", r.Forehead);
        Fact("jawline", r.Jawline);
        Fact("current_hair_length", r.HairLength);
        Fact("hair_texture", r.HairTexture);
        Fact("hair_density", r.HairDensity);
        Fact("hair_color", r.HairColor);
        Fact("hairline", r.Hairline);
        Fact("facial_hair", r.FacialHair);
        sb.AppendLine($"- glasses: {(r.Glasses ? "yes" : "no")}");
        sb.AppendLine();
        sb.AppendLine("Client preferences:");
        sb.AppendLine("- kind of haircuts: " + p.Audience switch
        {
            "men" => "men's haircuts",
            "women" => "women's haircuts",
            _ => "any (do not guess the client's gender, offer a mix of men's, women's and unisex options)"
        });
        sb.AppendLine("- wanted length: " + p.LengthWish switch
        {
            "short" => "short (very short, crop or up to the chin); all 5 options must be short",
            "medium" => "medium (about chin to shoulders); all 5 options must be medium",
            "long" => "long (below the shoulders); all 5 options must be long",
            _ => "no preference"
        });
        sb.AppendLine("- style: " + p.Style switch
        {
            "alt" => "informal / alternative (for example wolf cut, mullet, shag, textured crop, emo or grunge fringe); all 5 options should be of this kind",
            "classic" => "everyday and classic, easy to wear",
            _ => "no preference"
        });
        sb.AppendLine("- low maintenance wanted: " + (p.LowCare ? "yes, prefer styles that need little daily care" : "no"));
        return sb.ToString();
    }

    class AdviceDto
    {
        public List<HaircutDto>? Haircuts { get; set; }
    }

    class HaircutDto
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? Length { get; set; }
        public double Maintenance { get; set; } = 2;
        public double Match { get; set; }
        public string[]? Reasons { get; set; }
        public string[]? Cautions { get; set; }
        public string? StylingTip { get; set; }
        public string? AskBarber { get; set; }
        public string? Trend { get; set; }
    }

    const string SystemPrompt = """
        You are an experienced hair stylist and barber with up-to-date knowledge of 2026-2027 haircut trends,
        including alternative and informal styles such as wolf cut, mullet, shag and textured crops.
        You see one client's portrait photo and a short list of facts about their face and hair.
        Recommend the 5 haircuts or hairstyles that would suit this person best.

        Rules:
        1) You are NOT limited to any fixed list. Choose styles yourself, based on what you actually see in the photo
           (face outline, forehead, jaw, current hair length, texture, density, hairline, beard, glasses).
        2) Respect the client's preferences from the request. If the kind of haircuts is "any", do not guess the client's gender.
        3) Prefer realistic options: consider the current hair length and texture. If a style needs longer hair, say so in cautions.
        4) Never identify the person. Do not report or infer age, gender, ethnicity, health conditions or emotions.
        5) Be honest: if the photo makes something unclear, lower the match score and mention it.
        6) Give each haircut its original, international name, usually in English, exactly as stylists and barbers call it
           (for example Wolf Cut, Textured Crop, Curtain Bangs, Burst Fade, Lob). Do NOT translate it into Russian and do NOT
           transliterate it into Cyrillic.
        7) Write all other text fields (description, reasons, cautions, styling_tip, ask_barber, trend) in Russian.
           Keep each text short: one or two sentences.

        Return ONLY a JSON object (no markdown, no extra text) with exactly this shape:
        {
          "haircuts": [
            {
              "name": "original name of the haircut, e.g. Wolf Cut (do not translate)",
              "description": "what it looks like",
              "length": one of "very_short", "short", "medium", "long",
              "maintenance": 1, 2 or 3 (1 = minimal care, 3 = daily styling),
              "match": number from 0 to 100, how well it suits this client,
              "reasons": ["up to 3 short reasons why it suits this client's face and hair"],
              "cautions": ["up to 2 short things to consider"],
              "styling_tip": "one short styling tip",
              "ask_barber": "one short phrase in Russian the client can say to the barber; the haircut name inside it stays in its original form",
              "trend": "a short note if the style is trending now, otherwise an empty string"
            }
          ]
        }
        """;
}
