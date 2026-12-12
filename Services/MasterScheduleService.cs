using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Npgsql;
using NpgsqlTypes;

namespace yt.Services;

public record MasterDay(string Name, string Profession, DateTime Date, List<WorkloadAppointment> Appointments);

// График загруженности мастера на сегодня. Мастер видит только свои записи.
public class MasterScheduleService(NpgsqlDataSource db, AuthenticationStateProvider auth)
{
    async Task<long> CurrentMasterIdAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        var raw = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!user.IsInRole("Employee") || raw is null || !raw.StartsWith("staff-") ||
            !long.TryParse(raw["staff-".Length..], out var id))
            throw new UnauthorizedAccessException("Только для мастера");
        return id;
    }

    public async Task<MasterDay?> GetTodayAsync()
    {
        var masterId = await CurrentMasterIdAsync();
        var today = DateTime.Today;

        string name, profession;
        await using (var cmd = db.CreateCommand(
            @"SELECT e.name, COALESCE(p.title, '')
              FROM employees e LEFT JOIN professions p ON p.id = e.profession_id
              WHERE e.id = @id AND e.dismissed_at IS NULL"))
        {
            cmd.Parameters.AddWithValue("id", masterId);
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return null;
            name = r.GetString(0);
            profession = r.GetString(1);
        }

        var list = new List<WorkloadAppointment>();
        await using (var cmd = db.CreateCommand(
            @"SELECT o.id, o.employee_id, o.appointment_date,
                     COALESCE(SUM(s.duration_minutes), 60),
                     COALESCE(u.name, '—'),
                     COALESCE(string_agg(s.name, ', ' ORDER BY od.id), ''),
                     COALESCE(o.total_price, 0)
              FROM orders o
              LEFT JOIN users u ON u.id = o.user_id
              LEFT JOIN order_details od ON od.order_id = o.id
              LEFT JOIN services s ON s.id = od.service_id
              WHERE o.employee_id = @emp
                AND o.appointment_date >= @from AND o.appointment_date < @to
              GROUP BY o.id, o.employee_id, o.appointment_date, u.name, o.total_price
              ORDER BY o.appointment_date"))
        {
            cmd.Parameters.AddWithValue("emp", masterId);
            cmd.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Timestamp) { Value = today });
            cmd.Parameters.Add(new NpgsqlParameter("to", NpgsqlDbType.Timestamp) { Value = today.AddDays(1) });
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var start = r.GetDateTime(2);
                list.Add(new WorkloadAppointment(
                    r.GetInt64(0), r.GetInt64(1), start,
                    start.AddMinutes(Convert.ToDouble(r.GetValue(3))),
                    r.GetString(4), r.GetString(5), r.GetDecimal(6)));
            }
        }

        return new MasterDay(name, profession, today, list);
    }
}
