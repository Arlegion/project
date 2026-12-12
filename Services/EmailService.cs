using System.Net;
using System.Net.Mail;
using System.Text;

namespace yt.Services;

public class EmailService(IConfiguration cfg, ILogger<EmailService> log)
{
    // Отправка письма с кодом 
    public async Task SendCodeAsync(string to, string code, string subject = "Код подтверждения регистрации")
    {
        var host = cfg["Smtp:Host"]?.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
          
            log.LogWarning("SMTP не настроен. Код для {Email}: {Code}", to, code);
            return;
        }

        var port = cfg.GetValue("Smtp:Port", 2525);
        var user = cfg["Smtp:User"]?.Trim();
        var password = cfg["Smtp:Password"]?.Trim();

    
        var from = cfg["Smtp:From"]?.Trim();
        if (string.IsNullOrWhiteSpace(from) || !MailAddress.TryCreate(from, out _))
            from = "noreply@salon.local";

        using var client = new SmtpClient(host, port)
        {
            Credentials = new NetworkCredential(user, password),
            EnableSsl = true
        };

        using var message = CreateMessage(from, to, subject, code);
        await client.SendMailAsync(message);
    }

    // Создание письма
    static MailMessage CreateMessage(string from, string to, string subject, string code) =>
        new(from, to)
        {
            Subject = subject,
            SubjectEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = true,
            Body = $"""
                <div style="font-family:Arial,sans-serif;max-width:420px">
                  <h2 style="color:#4a2c3f">Салон красоты</h2>
                  <p>Ваш код подтверждения:</p>
                  <p style="font-size:32px;font-weight:bold;letter-spacing:6px;margin:12px 0">{code}</p>
                  <p style="color:#666">Код действует 10 минут. Если вы его не запрашивали, просто проигнорируйте письмо.</p>
                </div>
                """
        };
}
