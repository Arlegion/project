namespace yt.Services;

// Хранилище файлов с фото клиентов. Файлы лежат вне wwwroot (App_Data/photos/<id клиента>/),
// поэтому по прямой ссылке недоступны: отдаются только владельцу через /photos/{id}.
// Папку можно изменить в настройках: "Photos": { "Path": "D:\\salon-photos" }.
public class PhotoStore
{
    public string Root { get; }

    public PhotoStore(IWebHostEnvironment env, IConfiguration config)
    {
        var configured = config["Photos:Path"];
        Root = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(env.ContentRootPath, "App_Data", "photos")
            : configured;
        Directory.CreateDirectory(Root);
    }

    // Имена строятся только из чисел и Guid, поэтому выйти за пределы папки нельзя
    string UserDir(long userId) => Path.Combine(Root, userId.ToString());

    string FilePath(long userId, Guid id, bool thumb)
    {
        var suffix = thumb ? "_t" : "";
        return Path.Combine(UserDir(userId), id.ToString("N") + suffix + ".jpg");
    }

    public async Task SaveAsync(long userId, Guid id, byte[] main, byte[] thumb, CancellationToken ct = default)
    {
        Directory.CreateDirectory(UserDir(userId));
        await File.WriteAllBytesAsync(FilePath(userId, id, false), main, ct);
        await File.WriteAllBytesAsync(FilePath(userId, id, true), thumb, ct);
    }

    public Stream? OpenRead(long userId, Guid id, bool thumb)
    {
        var path = FilePath(userId, id, thumb);
        return File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true)
            : null;
    }

    public void Delete(long userId, Guid id)
    {
        foreach (var thumb in new[] { false, true })
        {
            try { File.Delete(FilePath(userId, id, thumb)); }
            catch (IOException) { /* файл занят: останется до следующей очистки */ }
        }
    }

    // Вызывается при удалении клиента: в базе фото удаляются каскадом, файлы убираем здесь
    public void DeleteUser(long userId)
    {
        try
        {
            var dir = UserDir(userId);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (IOException) { }
    }
}
