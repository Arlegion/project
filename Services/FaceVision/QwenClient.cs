using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace yt.Services;

// Общий клиент модели Qwen-VL (Alibaba Cloud Model Studio, DashScope) по OpenAI-совместимому API.
// Через него работают и анализ лица, и подбор стрижек. Тот же код подходит для локального сервера
// (например, Ollama с моделью qwen2.5vl): достаточно указать другой BaseUrl, ключ для локального адреса не нужен.
//
// Настройки (appsettings.json или переменные окружения, например Qwen__ApiKey):
//   "Qwen": {
//     "ApiKey":   "...",                                              // ключ Model Studio
//     "Model":    "qwen3-vl-plus",
//     "BaseUrl":  "https://dashscope-intl.aliyuncs.com/compatible-mode/v1",
//     "JsonMode": true                                                // false, если модель не поддерживает response_format
//   }
// Адреса по регионам: Сингапур dashscope-intl.aliyuncs.com, Пекин dashscope.aliyuncs.com, США dashscope-us.aliyuncs.com.
public class QwenClient(HttpClient http, IConfiguration config, ILogger<QwenClient> log)
{
    const string DefaultBaseUrl = "https://dashscope-intl.aliyuncs.com/compatible-mode/v1";

    // Настройки разбора JSON-ответов модели
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public string ModelName => config["Qwen:Model"] is { Length: > 0 } m ? m : "qwen3-vl-plus";

    // Отправляет фото и текст, возвращает JSON-объект из ответа модели (в тексте запроса должно быть слово JSON)
    public async Task<string> ChatJsonAsync(string system, string userText, byte[] jpeg, int maxTokens,
        double temperature, CancellationToken ct = default)
    {
        var baseUrl = (config["Qwen:BaseUrl"] is { Length: > 0 } b ? b : DefaultBaseUrl).TrimEnd('/');
        var apiKey = config["Qwen:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey) && !IsLocal(baseUrl))
        {
            log.LogError("Не задан ключ Qwen:ApiKey. ИИ-сервис недоступен.");
            throw new FaceAnalysisException("ИИ-сервис временно недоступен. Попробуйте позже.");
        }

        var jsonMode = !string.Equals(config["Qwen:JsonMode"], "false", StringComparison.OrdinalIgnoreCase);

        var request = new JsonObject
        {
            ["model"] = ModelName,
            ["temperature"] = temperature,
            ["max_tokens"] = maxTokens,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray(
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) }
                        },
                        new JsonObject { ["type"] = "text", ["text"] = userText })
                })
        };
        // Режим JSON: модель возвращает корректный JSON
        if (jsonMode) request["response_format"] = new JsonObject { ["type"] = "json_object" };

        using var message = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/chat/completions")
        {
            Content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(message, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            log.LogError(ex, "Не удалось обратиться к ИИ-сервису");
            throw new FaceAnalysisException("ИИ-сервис не отвечает. Попробуйте чуть позже.", ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                log.LogError("ИИ-сервис вернул {Status}: {Body}", (int)response.StatusCode, body);
                throw new FaceAnalysisException(response.StatusCode switch
                {
                    HttpStatusCode.TooManyRequests => "ИИ-сервис сейчас перегружен. Попробуйте через несколько минут.",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "ИИ-сервис временно недоступен. Попробуйте позже.",
                    _ => "Не удалось получить ответ ИИ-сервиса. Попробуйте позже."
                });
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                var content = ReadContent(doc.RootElement);
                var json = ExtractJson(content);
                if (json.Length > 0) return json;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                log.LogError(ex, "Не удалось разобрать ответ ИИ-сервиса: {Body}", body);
                throw new FaceAnalysisException("Не удалось разобрать ответ ИИ. Попробуйте ещё раз.", ex);
            }

            log.LogError("В ответе ИИ-сервиса нет результата: {Body}", body);
            throw new FaceAnalysisException("ИИ не вернул результат. Попробуйте ещё раз.");
        }
    }

    static bool IsLocal(string baseUrl) => Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.IsLoopback;

    // Текст ответа модели: обычно строка, у некоторых серверов — массив частей
    static string ReadContent(JsonElement root)
    {
        var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content");
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return "";

        var sb = new StringBuilder();
        foreach (var part in content.EnumerateArray())
            if (part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                sb.Append(text.GetString());
        return sb.ToString();
    }

    // Если модель обернула JSON в ```json ... ``` или добавила пояснение, берём только сам объект
    static string ExtractJson(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : "";
    }
}
