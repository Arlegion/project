using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;

namespace yt.Services;

public class LoginChallenge(AppUser user)
{
    public AppUser User { get; } = user;
    internal byte[] CodeHash = [];
    internal DateTime CodeExpires;
    internal DateTime LastSent;
    internal int Attempts;
}

public class LoginVerifier(IMemoryCache cache, EmailService mail)
{
    static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);
    static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);
    const int MaxAttempts = 5;
    const string Subject = "Код для входа";

    public async Task<string> StartAsync(AppUser user)
    {
        var token = Guid.NewGuid().ToString("N");
        var ch = new LoginChallenge(user);
        cache.Set(token, ch, TimeSpan.FromMinutes(30));
        try { await SendNewCodeAsync(ch); }
        catch { cache.Remove(token); throw; }
        return token;
    }

    public AppUser? Get(string? token) => GetChallenge(token)?.User;

    public async Task<(bool Ok, string Message)> ResendAsync(string? token)
    {
        var ch = GetChallenge(token);
        if (ch is null) return (false, "Сессия входа истекла. Войдите заново.");

        var wait = Cooldown - (DateTime.UtcNow - ch.LastSent);
        if (wait > TimeSpan.Zero)
            return (false, $"Повторно отправить код можно через {(int)wait.TotalSeconds + 1} сек.");

        try { await SendNewCodeAsync(ch); }
        catch { return (false, "Не удалось отправить письмо."); }
        return (true, "Новый код отправлен.");
    }

    public (VerifyStatus Status, AppUser? User) Verify(string? token, string code)
    {
        var ch = GetChallenge(token);
        if (ch is null) return (VerifyStatus.NotFound, null);
        if (DateTime.UtcNow > ch.CodeExpires) return (VerifyStatus.Expired, null);
        if (ch.Attempts >= MaxAttempts) return (VerifyStatus.TooManyAttempts, null);

        ch.Attempts++;
        var ok = CryptographicOperations.FixedTimeEquals(ch.CodeHash, Hash(code.Trim()));
        return ok ? (VerifyStatus.Ok, ch.User) : (VerifyStatus.Wrong, null);
    }

    public void Remove(string? token) { if (token is not null) cache.Remove(token); }

    LoginChallenge? GetChallenge(string? token) =>
        token is not null && cache.TryGetValue(token, out LoginChallenge? ch) ? ch : null;

    async Task SendNewCodeAsync(LoginChallenge ch)
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        ch.CodeHash = Hash(code);
        ch.CodeExpires = DateTime.UtcNow + CodeLife;
        ch.LastSent = DateTime.UtcNow;
        ch.Attempts = 0;
        await mail.SendCodeAsync(ch.User.Email!, code, Subject);
    }

    static byte[] Hash(string c) => SHA256.HashData(Encoding.UTF8.GetBytes(c));
}
