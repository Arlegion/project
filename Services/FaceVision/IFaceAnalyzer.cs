namespace yt.Services;

// Ошибка анализа с понятным клиенту текстом
public class FaceAnalysisException(string message, Exception? inner = null) : Exception(message, inner);

// Анализатор лица. Сейчас реализован через модель Qwen-VL (QwenFaceAnalyzer).
// Чтобы перейти на локальную модель (например, ONNX), достаточно написать другую реализацию
// этого интерфейса и заменить её в Program.cs: остальной код менять не нужно.
public interface IFaceAnalyzer
{
    string ModelName { get; }

    // На вход подаётся подготовленное фото (JPEG после PhotoProcessor)
    Task<RawFaceAnalysis> AnalyzeAsync(byte[] jpeg, CancellationToken ct = default);
}
