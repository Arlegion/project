using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace yt.Services;

// Оценка качества снимка (мягкая: только предупреждения, фото не отклоняется)
public record PhotoQuality(double Brightness, double Sharpness, List<string> Warnings);

// Результат предобработки: готовые к сохранению файлы и сведения о снимке
public record ProcessedPhoto(byte[] Main, byte[] Thumb, int Width, int Height, string Sha256, PhotoQuality Quality);

// Предобработка загружаемых фото. Здесь же в будущем можно подключить этап
// «поиск лица → подбор причёски»: на вход ему пойдёт ProcessedPhoto.Main.
public class PhotoProcessor(ILogger<PhotoProcessor> log)
{
    public const long MaxUploadBytes = 8 * 1024 * 1024;   // размер загружаемого файла
    public const int MinSide = 480;                       // минимум по меньшей стороне, px
    public const int RecommendedSide = 720;               // ниже — предупреждение о низком разрешении
    public const int MaxSide = 1600;                      // рабочий размер по большей стороне, px
    public const int ThumbSize = 320;                     // квадратная миниатюра, px
    const long MaxPixels = 40_000_000;                    // защита от «бомб» с огромным разрешением

    // Пороги мягких проверок (подбираются опытным путём)
    const double DarkBelow = 70, BrightAbove = 195, BlurBelow = 30;

    static readonly string[] AllowedFormats = { "JPEG", "PNG", "WEBP" };

    public async Task<(ProcessedPhoto? Photo, string? Error)> ProcessAsync(byte[] bytes, CancellationToken ct = default)
        => await Task.Run(() => Process(bytes), ct);

    (ProcessedPhoto? Photo, string? Error) Process(byte[] bytes)
    {
        try
        {
            // 1. Проверка по содержимому файла, а не по расширению
            ImageInfo info;
            using (var probe = new MemoryStream(bytes))
            {
                try { info = Image.Identify(probe); }
                catch (Exception ex) when (ex is UnknownImageFormatException or InvalidImageContentException or NotSupportedException)
                {
                    return (null, "Не удалось распознать изображение. Загрузите фото в формате JPG, PNG или WebP.");
                }
            }
            if (info is null)
                return (null, "Не удалось распознать изображение. Загрузите фото в формате JPG, PNG или WebP.");

            var format = info.Metadata.DecodedImageFormat?.Name ?? "";
            if (!AllowedFormats.Contains(format, StringComparer.OrdinalIgnoreCase))
                return (null, "Формат не поддерживается. Загрузите фото в формате JPG, PNG или WebP.");

            if ((long)info.Width * info.Height > MaxPixels)
                return (null, "Слишком большое разрешение. Загрузите фото поменьше.");
            if (Math.Min(info.Width, info.Height) < MinSide)
                return (null, $"Фото слишком маленькое ({info.Width}×{info.Height}). Нужно не менее {MinSide} пикселей по меньшей стороне.");

            // 2. Загрузка (только первый кадр, чтобы анимация не раздувала обработку)
            using var input = new MemoryStream(bytes);
            using var image = Image.Load<Rgba32>(new DecoderOptions { MaxFrames = 1 }, input);

            // 3. Прозрачность → белый фон, поворот по EXIF-ориентации
            image.Mutate(x => x.BackgroundColor(Color.White).AutoOrient());

            // 4. Удаляем метаданные, в которых могут быть геопозиция, модель телефона, дата съёмки
            image.Metadata.ExifProfile = null;
            image.Metadata.XmpProfile = null;
            image.Metadata.IptcProfile = null;

            // 5. Единый рабочий размер (маленькие не растягиваем)
            if (Math.Max(image.Width, image.Height) > MaxSide)
                image.Mutate(x => x.Resize(new ResizeOptions { Size = new Size(MaxSide, MaxSide), Mode = ResizeMode.Max }));

            // 6. Оценка качества
            var quality = Assess(image);

            // 7. Сохранение: рабочая копия и квадратная миниатюра, оба JPEG без метаданных
            byte[] main;
            using (var ms = new MemoryStream())
            {
                image.Save(ms, new JpegEncoder { Quality = 90 });
                main = ms.ToArray();
            }

            byte[] thumb;
            using (var small = image.Clone(x => x.Resize(new ResizeOptions
            {
                Size = new Size(ThumbSize, ThumbSize),
                Mode = ResizeMode.Crop
            })))
            using (var ms = new MemoryStream())
            {
                small.Save(ms, new JpegEncoder { Quality = 80 });
                thumb = ms.ToArray();
            }

            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            return (new ProcessedPhoto(main, thumb, image.Width, image.Height, hash, quality), null);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Не удалось обработать загруженное фото");
            return (null, "Не удалось обработать файл. Возможно, он повреждён. Попробуйте другое фото.");
        }
    }

    // Средняя яркость и резкость (дисперсия лапласиана) по уменьшенной копии в оттенках серого
    static PhotoQuality Assess(Image<Rgba32> image)
    {
        using var small = image.Clone(x => x
            .Resize(new ResizeOptions { Size = new Size(256, 256), Mode = ResizeMode.Max })
            .Grayscale());
        using var gray = small.CloneAs<L8>();

        int w = gray.Width, h = gray.Height;
        var data = new byte[w * h];
        gray.ProcessPixelRows(acc =>
        {
            for (var y = 0; y < h; y++)
            {
                var row = acc.GetRowSpan(y);
                for (var x = 0; x < w; x++) data[y * w + x] = row[x].PackedValue;
            }
        });

        double sum = 0;
        foreach (var b in data) sum += b;
        var brightness = sum / data.Length;

        double lapSum = 0, lapSq = 0;
        var n = 0;
        for (var y = 1; y < h - 1; y++)
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                double lap = 4 * data[i] - data[i - 1] - data[i + 1] - data[i - w] - data[i + w];
                lapSum += lap;
                lapSq += lap * lap;
                n++;
            }
        var mean = n == 0 ? 0 : lapSum / n;
        var sharpness = n == 0 ? 0 : lapSq / n - mean * mean;

        var warnings = new List<string>();
        if (brightness < DarkBelow) warnings.Add("Фото тёмное. Лучше сфотографироваться при дневном свете.");
        else if (brightness > BrightAbove) warnings.Add("Фото пересвечено. Уберите яркий свет или засветку.");
        if (sharpness < BlurBelow) warnings.Add("Фото нечёткое. Лучше сделать снимок без смазывания.");
        if (Math.Min(image.Width, image.Height) < RecommendedSide)
            warnings.Add($"Разрешение невысокое. Для точного подбора лучше от {RecommendedSide} пикселей.");
        if (image.Width > image.Height * 1.2)
            warnings.Add("Горизонтальное фото. Лучше вертикальный портрет, где видно лицо и причёску целиком.");

        return new PhotoQuality(Math.Round(brightness, 1), Math.Round(sharpness, 1), warnings);
    }
}
