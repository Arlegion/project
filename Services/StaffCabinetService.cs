using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Components.Authorization;
using Npgsql;
using NpgsqlTypes;

namespace yt.Services;

public record StaffProfile(string Name, string Login, string Profession, bool IsAdmin);
public record StaffStats(long Today, long Upcoming, long Clients, long Masters, long Services, long HiddenServices);
public record StaffAppointment(long Id, DateTime Start, string ClientName, string? MasterName, string Services, decimal Total);
public record StaffCabinetData(StaffProfile Profile, StaffStats? Stats, List<StaffAppointment> Upcoming);

// Личный кабинет сотрудника: администратор видит сводку по салону, мастер — свои ближайшие записи
public class StaffCabinetService(NpgsqlDataSource db, AuthenticationStateProvider auth)
{
    async Task<(long Id, bool IsAdmin)> CurrentStaffAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        var isAdmin = user.IsInRole("Admin");
        var raw = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!(isAdmin || user.IsInRole("Employee")) || raw is null || !raw.StartsWith("staff-") ||
            !long.TryParse(raw["staff-".Length..], out var id))
            throw new UnauthorizedAccessException("Только для сотрудников");
        return (id, isAdmin);
    }

    public async Task<StaffCabinetData?> GetAsync()
    {
        var (id, isAdmin) = await CurrentStaffAsync();

        StaffProfile? profile = null;
        await using (var cmd = db.CreateCommand(
            @"SELECT e.name, e.login, COALESCE(p.title, '—')
              FROM employees e LEFT JOIN professions p ON p.id = e.profession_id
              WHERE e.id = @id AND e.dismissed_at IS NULL"))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var r = await cmd.ExecuteReaderAsync();
            if (await r.ReadAsync()) profile = new StaffProfile(r.GetString(0), r.GetString(1), r.GetString(2), isAdmin);
        }
        if (profile is null) return null;

        StaffStats? stats = null;
        if (isAdmin)
        {
            var today = DateTime.Today;
            await using var cmd = db.CreateCommand(
                @"SELECT
                    (SELECT count(*) FROM orders WHERE appointment_date >= @today AND appointment_date < @tomorrow),
                    (SELECT count(*) FROM orders WHERE appointment_date > @now),
                    (SELECT count(*) FROM users),
                    (SELECT count(*) FROM employees e LEFT JOIN professions p ON p.id = e.profession_id
                       WHERE e.dismissed_at IS NULL
                         AND NOT (COALESCE(p.title, '') ILIKE 'админ%'
                                  OR COALESCE(p.title, '') ILIKE 'Админ%')),
                    (SELECT count(*) FROM services),
                    (SELECT count(*) FROM services WHERE is_hidden)");
            cmd.Parameters.Add(new NpgsqlParameter("today", NpgsqlDbType.Timestamp) { Value = today });
            cmd.Parameters.Add(new NpgsqlParameter("tomorrow", NpgsqlDbType.Timestamp) { Value = today.AddDays(1) });
            cmd.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.Timestamp) { Value = DateTime.Now });
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            stats = new StaffStats(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2),
                r.GetInt64(3), r.GetInt64(4), r.GetInt64(5));
        }

        var upcoming = new List<StaffAppointment>();
        await using (var cmd = db.CreateCommand(
            @"SELECT o.id, o.appointment_date, u.name, e.name, COALESCE(o.total_price, 0),
                     COALESCE((SELECT string_agg(s.name, ', ' ORDER BY od.id)
                               FROM order_details od JOIN services s ON s.id = od.service_id
                               WHERE od.order_id = o.id), '')
              FROM orders o
              LEFT JOIN users u ON u.id = o.user_id
              LEFT JOIN employees e ON e.id = o.employee_id
              WHERE o.appointment_date > @now AND (@emp IS NULL OR o.employee_id = @emp)
              ORDER BY o.appointment_date
              LIMIT 8"))
        {
            cmd.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.Timestamp) { Value = DateTime.Now });
            cmd.Parameters.Add(new NpgsqlParameter("emp", NpgsqlDbType.Bigint) { Value = isAdmin ? DBNull.Value : id });
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                upcoming.Add(new StaffAppointment(r.GetInt64(0), r.GetDateTime(1),
                    r.IsDBNull(2) ? "—" : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetString(5), r.GetDecimal(4)));
        }

        return new StaffCabinetData(profile, stats, upcoming);
    }

    public async Task<(bool Ok, string? Error)> ChangePasswordAsync(string current, string newPassword)
    {
        var (id, _) = await CurrentStaffAsync();

        if (newPassword.Length < 6) return (false, "Новый пароль: минимум 6 символов.");
        if (newPassword == current) return (false, "Новый пароль должен отличаться от текущего.");

        string hash;
        await using (var get = db.CreateCommand("SELECT COALESCE(password_hash, '') FROM employees WHERE id = @id"))
        {
            get.Parameters.AddWithValue("id", id);
            if (await get.ExecuteScalarAsync() is not string h) return (false, "Сотрудник не найден.");
            hash = h;
        }

        bool ok;
        if (hash.StartsWith("$2"))
        {
            try { ok = BCrypt.Net.BCrypt.Verify(current, hash); } catch { ok = false; }
        }
        else
        {
            ok = hash.Length > 0 && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(hash), Encoding.UTF8.GetBytes(current));
        }
        if (!ok) return (false, "Текущий пароль указан неверно.");

        await using var up = db.CreateCommand("UPDATE employees SET password_hash = @h WHERE id = @id");
        up.Parameters.AddWithValue("h", BCrypt.Net.BCrypt.HashPassword(newPassword));
        up.Parameters.AddWithValue("id", id);
        await up.ExecuteNonQueryAsync();
        return (true, null);
    }
}
