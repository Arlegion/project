using System.Net.Mail;
using Microsoft.AspNetCore.Components.Authorization;
using Npgsql;
using NpgsqlTypes;

namespace yt.Services;

public record ClientRow(long Id, string Login, string Name, string? Email, string? Phone, DateOnly? Birth,
    long OrdersCount, decimal Spent);
public record ClientOrder(long Id, DateTime Start, string? EmployeeName, string? DiscountName, decimal Percent,
    decimal Total, string Services);
public record ClientInput(long Id, string Login, string Name, string Email, string? Phone, DateOnly? Birth);

// Управление клиентами для администратора: список, история записей, изменение, удаление
public class ClientService(NpgsqlDataSource db, AuthenticationStateProvider auth, PhotoStore photos)
{
    async Task EnsureAdminAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole("Admin")) throw new UnauthorizedAccessException("Только для администратора");
    }

    public async Task<List<ClientRow>> GetClientsAsync()
    {
        await EnsureAdminAsync();
        var list = new List<ClientRow>();
        await using var cmd = db.CreateCommand(
            @"SELECT u.id, u.login, u.name, u.email, u.phone_number, u.birth_date,
                     (SELECT count(*) FROM orders o WHERE o.user_id = u.id),
                     (SELECT COALESCE(SUM(o.total_price), 0) FROM orders o WHERE o.user_id = u.id)
              FROM users u
              ORDER BY u.name, u.id");
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new ClientRow(
                r.GetInt64(0), r.GetString(1), r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5),
                r.GetInt64(6), r.GetDecimal(7)));
        return list;
    }

    public async Task<List<ClientOrder>> GetOrdersAsync(long userId)
    {
        await EnsureAdminAsync();
        var list = new List<ClientOrder>();
        await using var cmd = db.CreateCommand(
            @"SELECT o.id, o.appointment_date, e.name, d.name, COALESCE(d.percent, 0), COALESCE(o.total_price, 0),
                     COALESCE((SELECT string_agg(s.name, ', ' ORDER BY od.id)
                               FROM order_details od JOIN services s ON s.id = od.service_id
                               WHERE od.order_id = o.id), '')
              FROM orders o
              LEFT JOIN employees e ON e.id = o.employee_id
              LEFT JOIN discounts d ON d.id = o.discount_id
              WHERE o.user_id = @u
              ORDER BY o.appointment_date DESC");
        cmd.Parameters.AddWithValue("u", userId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new ClientOrder(
                r.GetInt64(0), r.GetDateTime(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.GetDecimal(4), r.GetDecimal(5), r.GetString(6)));
        return list;
    }

    public async Task<(bool Ok, string? Error)> UpdateAsync(ClientInput c)
    {
        await EnsureAdminAsync();

        var login = c.Login.Trim();
        var name = c.Name.Trim();
        var email = c.Email.Trim().ToLowerInvariant();
        var phone = string.IsNullOrWhiteSpace(c.Phone) ? null : c.Phone.Trim();

        if (login.Length < 3 || login.Length > 50) return (false, "Логин: 3–50 символов.");
        if (name.Length == 0 || name.Length > 100) return (false, "Имя: от 1 до 100 символов.");
        if (!MailAddress.TryCreate(email, out _) || email.Length > 255) return (false, "Введите корректный email.");
        if (phone is not null && (phone.Length < 5 || phone.Length > 20)) return (false, "Телефон: 5–20 символов.");
        if (c.Birth is { } b && b > DateOnly.FromDateTime(DateTime.Today))
            return (false, "Дата рождения не может быть в будущем.");

        try
        {
            await using var conn = await db.OpenConnectionAsync();

            // Логин должен быть уникален среди клиентов и сотрудников (как при добавлении сотрудника)
            await using (var chk = new NpgsqlCommand(
                @"SELECT CASE
                           WHEN EXISTS (SELECT 1 FROM users WHERE lower(login) = lower(@l) AND id <> @id)
                             OR EXISTS (SELECT 1 FROM employees WHERE lower(login) = lower(@l)) THEN 'login'
                           WHEN EXISTS (SELECT 1 FROM users WHERE lower(email) = @e AND id <> @id) THEN 'email'
                           WHEN EXISTS (SELECT 1 FROM users WHERE phone_number = @p AND id <> @id) THEN 'phone'
                           ELSE '' END", conn))
            {
                chk.Parameters.AddWithValue("l", login);
                chk.Parameters.AddWithValue("e", email);
                chk.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Varchar) { Value = (object?)phone ?? DBNull.Value });
                chk.Parameters.AddWithValue("id", c.Id);
                var dup = (string)(await chk.ExecuteScalarAsync())!;
                if (dup == "login") return (false, "Этот логин уже занят.");
                if (dup == "email") return (false, "Этот email уже зарегистрирован.");
                if (dup == "phone") return (false, "Этот номер телефона уже зарегистрирован.");
            }

            await using var up = new NpgsqlCommand(
                @"UPDATE users SET login = @l, name = @n, email = @e, phone_number = @p, birth_date = @b
                  WHERE id = @id", conn);
            up.Parameters.AddWithValue("l", login);
            up.Parameters.AddWithValue("n", name);
            up.Parameters.AddWithValue("e", email);
            up.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Varchar) { Value = (object?)phone ?? DBNull.Value });
            up.Parameters.Add(new NpgsqlParameter("b", NpgsqlDbType.Date) { Value = (object?)c.Birth ?? DBNull.Value });
            up.Parameters.AddWithValue("id", c.Id);
            if (await up.ExecuteNonQueryAsync() != 1) return (false, "Клиент не найден (возможно, уже удалён).");
            return (true, null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return (false, "Логин, email или телефон уже заняты другим клиентом.");
        }
    }

    // Вместе с клиентом удаляются все его записи (ON DELETE CASCADE в базе)
    public async Task<bool> DeleteAsync(long id)
    {
        await EnsureAdminAsync();
        await using var cmd = db.CreateCommand("DELETE FROM users WHERE id = @id");
        cmd.Parameters.AddWithValue("id", id);
        var deleted = await cmd.ExecuteNonQueryAsync() == 1;
        if (deleted) photos.DeleteUser(id);   // записи о фото удалились каскадом, файлы убираем здесь
        return deleted;
    }
}
