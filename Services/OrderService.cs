using Npgsql;
using NpgsqlTypes;

namespace yt.Services;

public record NewOrderLine(long ServiceId, decimal Price, decimal Markup);
public record NewOrder(long EmployeeId, string MasterName, DateTime Start, int DurationMinutes, List<NewOrderLine> Lines);
public record CreatedOrder(long Id, string MasterName, DateTime Start, decimal Total, string? DiscountName, decimal Percent);
public record OrderResult(bool Ok, string? Error, List<CreatedOrder> Created);

public class OrderService(NpgsqlDataSource db)
{
    // Названия скидок
    internal const string FirstVisit = "Первый визит";
    internal const string Birthday = "Скидка именинника";
    internal const string Morning = "Утренний визит";

    record DiscountRow(long Id, string Name, decimal Percent);

    static OrderResult Fail(string error) => new(false, error, new());

 
    public async Task<OrderResult> CreateAsync(long userId, List<NewOrder> orders)
    {
        if (orders.Count == 0) return Fail("Нет данных для записи.");
        if (orders.Any(o => o.Start < DateTime.Now)) return Fail("Выбранное время уже прошло. Выберите другое.");

        for (var i = 0; i < orders.Count; i++)
            for (var j = i + 1; j < orders.Count; j++)
                if (orders[i].Start < orders[j].Start.AddMinutes(orders[j].DurationMinutes) &&
                    orders[j].Start < orders[i].Start.AddMinutes(orders[i].DurationMinutes))
                    return Fail("Время записей к разным мастерам пересекается. Выберите другое.");

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        // Скрытые администратором услуги записать нельзя
        await using (var hid = new NpgsqlCommand(
            "SELECT s.name FROM services s WHERE s.id = ANY(@ids) AND s.is_hidden LIMIT 1", conn, tx))
        {
            hid.Parameters.AddWithValue("ids", orders.SelectMany(o => o.Lines).Select(l => l.ServiceId).Distinct().ToArray());
            if (await hid.ExecuteScalarAsync() is string hiddenName)
                return Fail($"Услуга «{hiddenName}» сейчас недоступна для записи. Обновите страницу и выберите другие услуги.");
        }

        // К удалённому мастеру записаться нельзя
        await using (var gone = new NpgsqlCommand(
            "SELECT name FROM employees WHERE id = ANY(@ids) AND dismissed_at IS NOT NULL LIMIT 1", conn, tx))
        {
            gone.Parameters.AddWithValue("ids", orders.Select(o => o.EmployeeId).Distinct().ToArray());
            if (await gone.ExecuteScalarAsync() is string goneName)
                return Fail($"Мастер {goneName} больше не работает. Обновите страницу и выберите другого мастера.");
        }

        // Данные клиента
        DateOnly? birth;
        long previousOrders;
        await using (var cmd = new NpgsqlCommand(
            "SELECT birth_date, (SELECT count(*) FROM orders WHERE user_id = @u) FROM users WHERE id = @u", conn, tx))
        {
            cmd.Parameters.AddWithValue("u", userId);
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return Fail("Пользователь не найден. Войдите заново.");
            birth = r.IsDBNull(0) ? null : r.GetFieldValue<DateOnly>(0);
            previousOrders = r.GetInt64(1);
        }

        var discounts = new List<DiscountRow>();
        await using (var cmd = new NpgsqlCommand(
            "SELECT id, name, percent FROM discounts WHERE name = ANY(@n)", conn, tx))
        {
            cmd.Parameters.AddWithValue("n", new[] { FirstVisit, Birthday, Morning });
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                discounts.Add(new DiscountRow(r.GetInt64(0), r.GetString(1), r.GetDecimal(2)));
        }

        var created = new List<CreatedOrder>();
        foreach (var o in orders.OrderBy(x => x.Start))
        {
            // Блокировка мастера на время
            await using (var lk = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@e)", conn, tx))
            {
                lk.Parameters.AddWithValue("e", o.EmployeeId);
                await lk.ExecuteScalarAsync();
            }

            var end = o.Start.AddMinutes(o.DurationMinutes);
            if (await IsBusyAsync(conn, tx, o.EmployeeId, o.Start, end))
                return Fail($"Время {o.Start:dd.MM HH:mm} у мастера {o.MasterName} уже занято. Выберите другое.");

            var discount = PickDiscount(discounts, previousOrders == 0, birth, o.Start);
            var percent = discount?.Percent ?? 0;

            var lines = o.Lines
                .Select(l => (l.ServiceId, Price: Math.Round((l.Price + l.Markup) * (100 - percent) / 100, 2)))
                .ToList();
            var total = lines.Sum(l => l.Price);

            long orderId;
            await using (var ins = new NpgsqlCommand(
                @"INSERT INTO orders (user_id, employee_id, discount_id, appointment_date, total_price)
                  VALUES (@u, @e, @d, @t, @p) RETURNING id", conn, tx))
            {
                ins.Parameters.AddWithValue("u", userId);
                ins.Parameters.AddWithValue("e", o.EmployeeId);
                ins.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Bigint) { Value = (object?)discount?.Id ?? DBNull.Value });
                ins.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Timestamp) { Value = o.Start });
                ins.Parameters.AddWithValue("p", total);
                orderId = (long)(await ins.ExecuteScalarAsync())!;
            }

            foreach (var (serviceId, price) in lines)
            {
                await using var det = new NpgsqlCommand(
                    "INSERT INTO order_details (order_id, service_id, price_with_discount) VALUES (@o, @s, @p)", conn, tx);
                det.Parameters.AddWithValue("o", orderId);
                det.Parameters.AddWithValue("s", serviceId);
                det.Parameters.AddWithValue("p", price);
                await det.ExecuteNonQueryAsync();
            }

            created.Add(new CreatedOrder(orderId, o.MasterName, o.Start, total, discount?.Name, percent));
        }

        await tx.CommitAsync();
        return new OrderResult(true, null, created);
    }

 
    internal static async Task<bool> IsBusyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long employeeId, DateTime start, DateTime end, long? excludeOrderId = null)
    {
        await using var cmd = new NpgsqlCommand(
            @"SELECT o.appointment_date, COALESCE(SUM(s.duration_minutes), 60)
              FROM orders o
              LEFT JOIN order_details od ON od.order_id = o.id
              LEFT JOIN services s ON s.id = od.service_id
              WHERE o.employee_id = @e AND o.appointment_date >= @from AND o.appointment_date < @to
                AND (@x IS NULL OR o.id <> @x)
              GROUP BY o.id, o.appointment_date", conn, tx);
        cmd.Parameters.AddWithValue("e", employeeId);
        cmd.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Timestamp) { Value = start.AddHours(-12) });
        cmd.Parameters.Add(new NpgsqlParameter("to", NpgsqlDbType.Timestamp) { Value = end });
        cmd.Parameters.Add(new NpgsqlParameter("x", NpgsqlDbType.Bigint) { Value = (object?)excludeOrderId ?? DBNull.Value });
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var busyStart = r.GetDateTime(0);
            var busyEnd = busyStart.AddMinutes(Convert.ToDouble(r.GetValue(1)));
            if (start < busyEnd && busyStart < end) return true;
        }
        return false;
    }

    static DiscountRow? PickDiscount(List<DiscountRow> all, bool firstVisit, DateOnly? birth, DateTime start)
    {
        DiscountRow? best = null;
        void Consider(string name)
        {
            var d = all.FirstOrDefault(x => x.Name == name);
            if (d is not null && (best is null || d.Percent > best.Percent)) best = d;
        }

        if (firstVisit) Consider(FirstVisit);
        if (IsBirthday(birth, start)) Consider(Birthday);
        if (start.DayOfWeek is >= DayOfWeek.Monday and <= DayOfWeek.Friday && start.Hour >= 9 && start.Hour < 12)
            Consider(Morning);
        return best;
    }

 
    static bool IsBirthday(DateOnly? birth, DateTime start)
    {
        if (birth is null) return false;
        foreach (var year in new[] { start.Year, start.Year - 1 })
        {
            var day = Math.Min(birth.Value.Day, DateTime.DaysInMonth(year, birth.Value.Month));
            var diff = (start.Date - new DateTime(year, birth.Value.Month, day)).Days;
            if (diff is >= 0 and <= 3) return true;
        }
        return false;
    }
}
