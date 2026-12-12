using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;

namespace yt.Services;

public class PendingRegistration
{
    public string Login { get; init; } = "";
    public string Name { get; init; } = "";
    public string Email { get; init; } = "";
    public string Phone { get; init; } = "";
    public DateOnly? Birth { get; init; }
    public string PasswordHash { get; init; } = "";

    internal byte[] CodeHash = [];
    internal DateTime CodeExpires;
    internal DateTime LastSent;
    internal int Attempts;
}

public enum VerifyStatus { Ok, Wrong, Expired, TooManyAttempts, NotFound }

public class RegistrationVerifier(IMemoryCache cache, EmailService mail)
{
    static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);
    static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);
    const int MaxAttempts = 5;

    public async Task<string> StartAsync(PendingRegistration p)
    {
        var token = Guid.NewGuid().ToString("N");
        cache.Set(token, p, TimeSpan.FromMinutes(30));
        try { await SendNewCodeAsync(p); }
        catch { cache.Remove(token); throw; }
        return token;
    }

    public PendingRegistration? Get(string? token) =>
        token is not null && cache.TryGetValue(token, out PendingRegistration? p) ? p : null;

    public async Task<(bool Ok, string Message)> ResendAsync(string? token)
    {
        var p = Get(token);
        if (p is null) return (false, "Сессия регистрации истекла. Начните заново.");

        var wait = Cooldown - (DateTime.UtcNow - p.LastSent);
        if (wait > TimeSpan.Zero)
            return (false, $"Повторно отправить код можно через {(int)wait.TotalSeconds + 1} сек.");

        try { await SendNewCodeAsync(p); }
        catch { return (false, "Не удалось отправить письмо."); }
        return (true, "Новый код отправлен.");
    }

    public (VerifyStatus Status, PendingRegistration? Pending) Verify(string? token, string code)
    {
        var p = Get(token);
        if (p is null) return (VerifyStatus.NotFound, null);
        if (DateTime.UtcNow > p.CodeExpires) return (VerifyStatus.Expired, p);
        if (p.Attempts >= MaxAttempts) return (VerifyStatus.TooManyAttempts, p);

        p.Attempts++;
        var ok = CryptographicOperations.FixedTimeEquals(p.CodeHash, Hash(code.Trim()));
        return (ok ? VerifyStatus.Ok : VerifyStatus.Wrong, p);
    }

    public void Remove(string? token) { if (token is not null) cache.Remove(token); }

    async Task SendNewCodeAsync(PendingRegistration p)
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        p.CodeHash = Hash(code);
        p.CodeExpires = DateTime.UtcNow + CodeLife;
        p.LastSent = DateTime.UtcNow;
        p.Attempts = 0;
        await mail.SendCodeAsync(p.Email, code);
    }

    static byte[] Hash(string c) => SHA256.HashData(Encoding.UTF8.GetBytes(c));
}
