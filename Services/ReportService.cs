using Microsoft.AspNetCore.Components.Authorization;
using Npgsql;
using NpgsqlTypes;

namespace yt.Services;

public record TopService(string Name, long Sold, decimal Revenue);
public record MonthReport(decimal Revenue, long OrdersCount, decimal AverageCheck, List<TopService> TopServices);

// Отчёты за месяц: выручка и самые продаваемые услуги
public class ReportService(NpgsqlDataSource db, AuthenticationStateProvider auth)
{
    async Task EnsureAdminAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole("Admin")) throw new UnauthorizedAccessException("Только для администратора");
    }

    // Месяц определяется по дате записи. onlyPast = учитывать только уже состоявшиеся записи.
    public async Task<MonthReport> GetMonthAsync(int year, int month, bool onlyPast)
    {
        await EnsureAdminAsync();
        var from = new DateTime(year, month, 1);
        var to = from.AddMonths(1);

        void Bind(NpgsqlCommand c)
        {
            c.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Timestamp) { Value = from });
            c.Parameters.Add(new NpgsqlParameter("to", NpgsqlDbType.Timestamp) { Value = to });
            c.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.Timestamp) { Value = DateTime.Now });
            c.Parameters.AddWithValue("past", onlyPast);
        }

        decimal revenue; long count;
        await using (var cmd = db.CreateCommand(
            @"SELECT count(*),
                     COALESCE(SUM(COALESCE(o.total_price,
                                           (SELECT SUM(od.price_with_discount) FROM order_details od WHERE od.order_id = o.id),
                                           0)), 0)
              FROM orders o
              WHERE o.appointment_date >= @from AND o.appointment_date < @to
                AND (NOT @past OR o.appointment_date <= @now)"))
        {
            Bind(cmd);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            count = r.GetInt64(0);
            revenue = r.GetDecimal(1);
        }

        var top = new List<TopService>();
        await using (var cmd = db.CreateCommand(
            @"SELECT s.name, count(*), COALESCE(SUM(od.price_with_discount), 0)
              FROM order_details od
              JOIN orders o ON o.id = od.order_id
              JOIN services s ON s.id = od.service_id
              WHERE o.appointment_date >= @from AND o.appointment_date < @to
                AND (NOT @past OR o.appointment_date <= @now)
              GROUP BY s.id, s.name
              ORDER BY 2 DESC, 3 DESC, s.name
              LIMIT 10"))
        {
            Bind(cmd);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                top.Add(new TopService(r.GetString(0), r.GetInt64(1), r.GetDecimal(2)));
        }

        return new MonthReport(revenue, count, count == 0 ? 0 : Math.Round(revenue / count, 2), top);
    }
}
