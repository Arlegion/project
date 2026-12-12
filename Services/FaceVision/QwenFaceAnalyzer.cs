using System.Text.Json;

namespace yt.Services;

// Анализ лица через модель Qwen-VL: определяет форму лица, лоб, челюсть, параметры волос.
// Настройки модели и ключ описаны в QwenClient.
public class QwenFaceAnalyzer(QwenClient client) : IFaceAnalyzer
{
    public string ModelName => client.ModelName;

    public async Task<RawFaceAnalysis> AnalyzeAsync(byte[] jpeg, CancellationToken ct = default)
    {
        var json = await client.ChatJsonAsync(SystemPrompt, "Analyze this portrait and return the JSON object.", jpeg, 800, 0.1, ct);
        try
        {
            return JsonSerializer.Deserialize<RawFaceAnalysis>(json, QwenClient.JsonOptions)
                   ?? throw new FaceAnalysisException("Не удалось получить результат анализа. Попробуйте ещё раз.");
        }
        catch (JsonException ex)
        {
            throw new FaceAnalysisException("Не удалось разобрать результат анализа. Попробуйте ещё раз.", ex);
        }
    }

    
    const string SystemPrompt = """
        You are a visual feature extractor for a hair salon's haircut recommendation system.
        You look at one portrait photo and report ONLY the visual attributes that matter for choosing a haircut.

        Rules:
        1) Never identify the person or guess who they are.
        2) Do not report or infer age, gender, ethnicity, health conditions or emotions.
        3) Describe only what is actually visible. Use "unknown" when you cannot tell (for example, hair hidden by a hat).
        4) Face shape means the overall outline of the face, not the hairstyle.
        5) Be conservative with shape_confidence: use low values when the pose, light or hair make the outline unclear.
        6) If there is no clear human face, set face_detected to false and face_count to 0.

        Return ONLY a JSON object (no markdown, no comments, no extra text) with exactly these keys:
        {
          "face_detected": true or false,
          "face_count": integer, number of clearly visible human faces,
          "frontal": true or false, true if the head faces the camera (turned no more than about 20 degrees, not strongly tilted),
          "face_shape": one of "oval", "round", "square", "rectangular", "heart", "diamond", "triangle", "unknown",
          "shape_confidence": number from 0 to 1,
          "forehead": one of "low", "medium", "high", "unknown",
          "jawline": one of "narrow", "average", "wide", "unknown",
          "hair_length": one of "bald", "very_short", "short", "medium", "long", "unknown",
          "hair_texture": one of "straight", "wavy", "curly", "coily", "unknown",
          "hair_density": one of "thin", "medium", "thick", "unknown",
          "hair_color": one of "black", "dark_brown", "brown", "light_brown", "blond", "red", "gray", "white", "dyed", "unknown",
          "hairline": one of "straight", "rounded", "receding", "unknown",
          "facial_hair": one of "none", "stubble", "mustache", "beard", "unknown",
          "glasses": true or false,
          "obstructions": array with zero or more of "hair_over_face", "hat", "sunglasses", "mask", "hand", "other"
        }
        """;
}
