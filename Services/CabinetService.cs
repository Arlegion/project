using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Npgsql;

namespace yt.Services;

public record CabinetProfile(string Name, string Login, string? Email, string? Phone, DateOnly? Birth);
public record CabinetLine(string Name, decimal Price);
public record CabinetOrder(long Id, DateTime Start, int Minutes, string? MasterName, string? DiscountName, decimal Percent,
    decimal Total, List<CabinetLine> Lines)
{
    public DateTime End => Start.AddMinutes(Minutes);
    // Последний момент, когда запись ещё можно отменить: за сутки до начала
    public DateTime CancelDeadline => Start.AddDays(-CabinetService.CancelBeforeDays);
    public bool IsUpcoming => Start > DateTime.Now;
    public bool CanCancel => DateTime.Now <= CancelDeadline;
}
public record CabinetData(CabinetProfile Profile, List<CabinetOrder> Upcoming, List<CabinetOrder> Past);

// Личный кабинет клиента: данные берутся только для текущего авторизованного клиента
public class CabinetService(NpgsqlDataSource db, AuthenticationStateProvider auth)
{
    public const int CancelBeforeDays = 1;

    async Task<long> CurrentUserIdAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole("User") ||
            !long.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id))
            throw new UnauthorizedAccessException("Только для клиента");
        return id;
    }

    public async Task<CabinetData?> GetAsync()
    {
        var userId = await CurrentUserIdAsync();

        CabinetProfile? profile = null;
        await using (var cmd = db.CreateCommand(
            "SELECT name, login, email, phone_number, birth_date FROM users WHERE id = @u"))
        {
            cmd.Parameters.AddWithValue("u", userId);
            await using var r = await cmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
                profile = new CabinetProfile(
                    r.GetString(0), r.GetString(1),
                    r.IsDBNull(2) ? null : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4));
        }
        if (profile is null) return null;

        var orders = new List<CabinetOrder>();
        await using (var cmd = db.CreateCommand(
            @"SELECT o.id, o.appointment_date, e.name, d.name, COALESCE(d.percent, 0), COALESCE(o.total_price, 0),
                     COALESCE((SELECT SUM(s.duration_minutes) FROM order_details od
                               JOIN services s ON s.id = od.service_id WHERE od.order_id = o.id), 60)
              FROM orders o
              LEFT JOIN employees e ON e.id = o.employee_id
              LEFT JOIN discounts d ON d.id = o.discount_id
              WHERE o.user_id = @u
              ORDER BY o.appointment_date"))
        {
            cmd.Parameters.AddWithValue("u", userId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                orders.Add(new CabinetOrder(
                    r.GetInt64(0), r.GetDateTime(1), Convert.ToInt32(r.GetValue(6)),
                    r.IsDBNull(2) ? null : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetDecimal(4), r.GetDecimal(5), new List<CabinetLine>()));
        }

        if (orders.Count > 0)
        {
            var byId = orders.ToDictionary(o => o.Id);
            await using var cmd = db.CreateCommand(
                @"SELECT od.order_id, s.name, od.price_with_discount
                  FROM order_details od JOIN services s ON s.id = od.service_id
                  WHERE od.order_id = ANY(@ids) ORDER BY od.id");
            cmd.Parameters.AddWithValue("ids", byId.Keys.ToArray());
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                byId[r.GetInt64(0)].Lines.Add(new CabinetLine(r.GetString(1), r.GetDecimal(2)));
        }

        var now = DateTime.Now;
        var upcoming = orders.Where(o => o.Start > now).OrderBy(o => o.Start).ToList();
        var past = orders.Where(o => o.Start <= now).OrderByDescending(o => o.Start).ToList();
        return new CabinetData(profile, upcoming, past);
    }

    // Отмена записи: только своей и не позднее чем за сутки до её начала
    public async Task<(bool Ok, string? Error)> CancelAsync(long orderId)
    {
        var userId = await CurrentUserIdAsync();

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        DateTime start;
        await using (var get = new NpgsqlCommand(
            "SELECT appointment_date FROM orders WHERE id = @id AND user_id = @u FOR UPDATE", conn, tx))
        {
            get.Parameters.AddWithValue("id", orderId);
            get.Parameters.AddWithValue("u", userId);
            if (await get.ExecuteScalarAsync() is not DateTime s)
                return (false, "Запись не найдена (возможно, она уже отменена).");
            start = s;
        }

        if (DateTime.Now > start.AddDays(-CancelBeforeDays))
            return (false, "Отменить запись можно не позднее чем за сутки до её начала. Если нужно что-то изменить, свяжитесь с администратором.");

        await using (var del = new NpgsqlCommand("DELETE FROM orders WHERE id = @id AND user_id = @u", conn, tx))
        {
            del.Parameters.AddWithValue("id", orderId);
            del.Parameters.AddWithValue("u", userId);
            await del.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
        return (true, null);
    }
}
