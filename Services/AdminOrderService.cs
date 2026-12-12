using Microsoft.AspNetCore.Components.Authorization;
using Npgsql;
using NpgsqlTypes;

namespace yt.Services;

public record AdminLine(long ServiceId, string Name, decimal Price);
public record AdminOrder(long Id, string UserName, string UserLogin, long? EmployeeId, string? EmployeeName,
    DateTime Start, long? DiscountId, string? DiscountName, decimal Percent, decimal Total, List<AdminLine> Lines);
public record DiscountItem(long Id, string Name, decimal Percent);
public record UpdateOrder(long OrderId, long EmployeeId, DateTime Start, long? DiscountId, List<long> ServiceIds);

public class AdminOrderService(NpgsqlDataSource db, AuthenticationStateProvider auth)
{
    const int OpenHour = 9, CloseHour = 20;

   
    async Task EnsureAdminAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole("Admin")) throw new UnauthorizedAccessException("Только для администратора");
    }

    public async Task<List<AdminOrder>> GetOrdersAsync()
    {
        await EnsureAdminAsync();
        var orders = new List<AdminOrder>();
        await using (var cmd = db.CreateCommand(
            @"SELECT o.id, u.name, u.login, o.employee_id, e.name, o.appointment_date,
                     o.discount_id, d.name, COALESCE(d.percent, 0), COALESCE(o.total_price, 0)
              FROM orders o
              LEFT JOIN users u ON u.id = o.user_id
              LEFT JOIN employees e ON e.id = o.employee_id
              LEFT JOIN discounts d ON d.id = o.discount_id
              ORDER BY o.appointment_date DESC
              LIMIT 300"))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
                orders.Add(new AdminOrder(
                    r.GetInt64(0),
                    r.IsDBNull(1) ? "—" : r.GetString(1),
                    r.IsDBNull(2) ? "" : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetInt64(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetDateTime(5),
                    r.IsDBNull(6) ? null : r.GetInt64(6),
                    r.IsDBNull(7) ? null : r.GetString(7),
                    r.GetDecimal(8),
                    r.GetDecimal(9),
                    new List<AdminLine>()));

        if (orders.Count == 0) return orders;
        var byId = orders.ToDictionary(o => o.Id);
        await using (var cmd = db.CreateCommand(
            @"SELECT od.order_id, od.service_id, s.name, od.price_with_discount
              FROM order_details od JOIN services s ON s.id = od.service_id
              WHERE od.order_id = ANY(@ids) ORDER BY od.id"))
        {
            cmd.Parameters.AddWithValue("ids", byId.Keys.ToArray());
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                byId[r.GetInt64(0)].Lines.Add(new AdminLine(r.GetInt64(1), r.GetString(2), r.GetDecimal(3)));
        }
        return orders;
    }

    // Один заказ со списком услуг
    public async Task<AdminOrder?> GetOrderAsync(long id)
    {
        await EnsureAdminAsync();
        AdminOrder? order = null;
        await using (var cmd = db.CreateCommand(
            @"SELECT o.id, u.name, u.login, o.employee_id, e.name, o.appointment_date,
                     o.discount_id, d.name, COALESCE(d.percent, 0), COALESCE(o.total_price, 0)
              FROM orders o
              LEFT JOIN users u ON u.id = o.user_id
              LEFT JOIN employees e ON e.id = o.employee_id
              LEFT JOIN discounts d ON d.id = o.discount_id
              WHERE o.id = @id"))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var r = await cmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
                order = new AdminOrder(
                    r.GetInt64(0),
                    r.IsDBNull(1) ? "—" : r.GetString(1),
                    r.IsDBNull(2) ? "" : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetInt64(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetDateTime(5),
                    r.IsDBNull(6) ? null : r.GetInt64(6),
                    r.IsDBNull(7) ? null : r.GetString(7),
                    r.GetDecimal(8), r.GetDecimal(9), new List<AdminLine>());
        }
        if (order is null) return null;

        await using (var cmd = db.CreateCommand(
            @"SELECT od.service_id, s.name, od.price_with_discount
              FROM order_details od JOIN services s ON s.id = od.service_id
              WHERE od.order_id = @id ORDER BY od.id"))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                order.Lines.Add(new AdminLine(r.GetInt64(0), r.GetString(1), r.GetDecimal(2)));
        }
        return order;
    }

    public async Task<List<DiscountItem>> GetDiscountsAsync()
    {
        await EnsureAdminAsync();
        var list = new List<DiscountItem>();
        await using var cmd = db.CreateCommand("SELECT id, name, percent FROM discounts ORDER BY id");
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(new DiscountItem(r.GetInt64(0), r.GetString(1), r.GetDecimal(2)));
        return list;
    }

    // Изменение заказа
    public async Task<(bool Ok, string? Error)> UpdateAsync(UpdateOrder u)
    {
        await EnsureAdminAsync();
        if (u.ServiceIds.Count == 0) return (false, "Выберите хотя бы одну услугу.");

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        // Мастер
        long professionId; decimal markup;
        await using (var c = new NpgsqlCommand(
            @"SELECT e.profession_id, e.price_markup, e.dismissed_at IS NOT NULL,
                     COALESCE((SELECT o.employee_id = e.id FROM orders o WHERE o.id = @o), false)
              FROM employees e WHERE e.id = @e", conn, tx))
        {
            c.Parameters.AddWithValue("e", u.EmployeeId);
            c.Parameters.AddWithValue("o", u.OrderId);
            await using var r = await c.ExecuteReaderAsync();
            if (!await r.ReadAsync() || r.IsDBNull(0)) return (false, "Мастер не найден или у него не указана профессия.");
            professionId = r.GetInt64(0);
            markup = r.GetDecimal(1);
            // Удалённого мастера нельзя назначить на заказ, но у его прежних заказов он остаётся
            if (r.GetBoolean(2) && !r.GetBoolean(3))
                return (false, "Этот сотрудник удалён. Выберите другого мастера.");
        }

        // Услуги
        var services = new List<(long Id, string Name, decimal Price, int Minutes, bool Can)>();
        await using (var c = new NpgsqlCommand(
            @"SELECT s.id, s.name, s.price, s.duration_minutes,
                     EXISTS (SELECT 1 FROM service_professions sp WHERE sp.service_id = s.id AND sp.profession_id = @p)
              FROM services s WHERE s.id = ANY(@ids)", conn, tx))
        {
            c.Parameters.AddWithValue("p", professionId);
            c.Parameters.AddWithValue("ids", u.ServiceIds.Distinct().ToArray());
            await using var r = await c.ExecuteReaderAsync();
            while (await r.ReadAsync())
                services.Add((r.GetInt64(0), r.GetString(1), r.GetDecimal(2), r.GetInt32(3), r.GetBoolean(4)));
        }
        if (services.Count != u.ServiceIds.Distinct().Count()) return (false, "Одна из услуг не найдена.");
        var bad = services.FirstOrDefault(s => !s.Can);
        if (bad.Name is not null) return (false, $"Выбранный мастер не выполняет услугу «{bad.Name}».");

        
        decimal percent = 0;
        if (u.DiscountId is { } did)
        {
            await using var c = new NpgsqlCommand("SELECT percent FROM discounts WHERE id = @d", conn, tx);
            c.Parameters.AddWithValue("d", did);
            if (await c.ExecuteScalarAsync() is not decimal pct) return (false, "Скидка не найдена.");
            percent = pct;
        }

        // Время
        var end = u.Start.AddMinutes(services.Sum(s => s.Minutes));
        if (u.Start < u.Start.Date.AddHours(OpenHour) || end > u.Start.Date.AddHours(CloseHour))
            return (false, $"Запись должна укладываться в рабочее время {OpenHour}:00–{CloseHour}:00.");

        await using (var lk = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@e)", conn, tx))
        {
            lk.Parameters.AddWithValue("e", u.EmployeeId);
            await lk.ExecuteScalarAsync();
        }
        if (await OrderService.IsBusyAsync(conn, tx, u.EmployeeId, u.Start, end, u.OrderId))
            return (false, $"Время {u.Start:dd.MM.yyyy HH:mm} у этого мастера уже занято.");

        var lines = services
            .Select(s => (s.Id, Price: Math.Round((s.Price + markup) * (100 - percent) / 100, 2))).ToList();
        var total = lines.Sum(l => l.Price);

        await using (var up = new NpgsqlCommand(
            @"UPDATE orders SET employee_id = @e, discount_id = @d, appointment_date = @t, total_price = @p
              WHERE id = @id", conn, tx))
        {
            up.Parameters.AddWithValue("e", u.EmployeeId);
            up.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Bigint) { Value = (object?)u.DiscountId ?? DBNull.Value });
            up.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Timestamp) { Value = u.Start });
            up.Parameters.AddWithValue("p", total);
            up.Parameters.AddWithValue("id", u.OrderId);
            if (await up.ExecuteNonQueryAsync() != 1) return (false, "Заказ не найден (возможно, уже удалён).");
        }

        await using (var del = new NpgsqlCommand("DELETE FROM order_details WHERE order_id = @id", conn, tx))
        {
            del.Parameters.AddWithValue("id", u.OrderId);
            await del.ExecuteNonQueryAsync();
        }
        foreach (var (serviceId, price) in lines)
        {
            await using var det = new NpgsqlCommand(
                "INSERT INTO order_details (order_id, service_id, price_with_discount) VALUES (@o, @s, @p)", conn, tx);
            det.Parameters.AddWithValue("o", u.OrderId);
            det.Parameters.AddWithValue("s", serviceId);
            det.Parameters.AddWithValue("p", price);
            await det.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        return (true, null);
    }

    public async Task<bool> DeleteAsync(long orderId)
    {
        await EnsureAdminAsync();
        await using var cmd = db.CreateCommand("DELETE FROM orders WHERE id = @id");   
        cmd.Parameters.AddWithValue("id", orderId);
        return await cmd.ExecuteNonQueryAsync() == 1;
    }
}
