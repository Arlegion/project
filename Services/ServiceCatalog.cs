using Npgsql;

namespace yt.Services;

public record ServiceItem(long Id, string Name, string? Description, decimal Price, long[] ProfessionIds, int Duration, bool IsHidden = false);
public record MasterItem(long Id, string Name, long ProfessionId, string Profession, decimal Markup, bool Dismissed = false);

public class ServiceCatalog(NpgsqlDataSource db)
{

    // Клиентам показываются только открытые услуги; администратору — все (includeHidden = true)
    public async Task<List<ServiceItem>> GetAllAsync(bool includeHidden = false)
    {
        var list = new List<ServiceItem>();
        await using var cmd = db.CreateCommand(
            @"SELECT s.id, s.name, s.description, s.price, s.duration_minutes,
                     COALESCE(array_agg(sp.profession_id) FILTER (WHERE sp.profession_id IS NOT NULL), '{}'::bigint[]),
                     s.is_hidden
              FROM services s
              LEFT JOIN service_professions sp ON sp.service_id = s.id
              WHERE @all OR NOT s.is_hidden
              GROUP BY s.id
              ORDER BY s.id");
        cmd.Parameters.AddWithValue("all", includeHidden);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new ServiceItem(
                r.GetInt64(0),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.GetDecimal(3),
                r.GetFieldValue<long[]>(5),
                r.GetInt32(4),
                r.GetBoolean(6)));
        return list;
    }

    // Занятое время мастера:
    public async Task<List<(DateTime Start, DateTime End)>> GetBusyAsync(long employeeId, DateTime from, DateTime to)
    {
        var list = new List<(DateTime, DateTime)>();
        await using var cmd = db.CreateCommand(
            @"SELECT o.appointment_date, COALESCE(SUM(s.duration_minutes), 60)
              FROM orders o
              LEFT JOIN order_details od ON od.order_id = o.id
              LEFT JOIN services s ON s.id = od.service_id
              WHERE o.employee_id = @emp
                AND o.appointment_date >= @from AND o.appointment_date < @to
              GROUP BY o.id, o.appointment_date");
        cmd.Parameters.AddWithValue("emp", employeeId);
        cmd.Parameters.Add(new NpgsqlParameter("from", NpgsqlTypes.NpgsqlDbType.Timestamp) { Value = from.AddHours(-12) });
        cmd.Parameters.Add(new NpgsqlParameter("to", NpgsqlTypes.NpgsqlDbType.Timestamp) { Value = to });
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var start = r.GetDateTime(0);
            list.Add((start, start.AddMinutes(Convert.ToDouble(r.GetValue(1)))));
        }
        return list;
    }

    // Только сотрудники, чья профессия связана хотя бы с одной услугой 
    // forClients = true: только мастера, у которых есть хотя бы одна открытая услуга
    // includeDismissed = true: добавить удалённых мастеров (для истории: их заказы и загрузка не пропадают)
    public async Task<List<MasterItem>> GetMastersAsync(bool forClients = false, bool includeDismissed = false)
    {
        var list = new List<MasterItem>();
        await using var cmd = db.CreateCommand(
            @"SELECT e.id, e.name || CASE WHEN e.dismissed_at IS NOT NULL THEN ' (удалён)' ELSE '' END,
                     e.profession_id, p.title, e.price_markup, e.dismissed_at IS NOT NULL
              FROM employees e
              JOIN professions p ON p.id = e.profession_id
              WHERE (@dismissed OR e.dismissed_at IS NULL)
                AND EXISTS (SELECT 1 FROM service_professions sp
                            JOIN services s ON s.id = sp.service_id
                            WHERE sp.profession_id = e.profession_id AND (NOT @client OR NOT s.is_hidden))
              ORDER BY e.name");
        cmd.Parameters.AddWithValue("client", forClients);
        cmd.Parameters.AddWithValue("dismissed", includeDismissed);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new MasterItem(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetDecimal(4), r.GetBoolean(5)));
        return list;
    }
}
