using Microsoft.AspNetCore.Components.Authorization;
using Npgsql;
using NpgsqlTypes;

namespace yt.Services;


public record WorkloadAppointment(long OrderId, long EmployeeId, DateTime Start, DateTime End,
    string Client, string Services, decimal Total);

public class WorkloadService(NpgsqlDataSource db, AuthenticationStateProvider auth)
{
  
    public const int OpenHour = 9, CloseHour = 20;
    public const int WorkMinutesPerDay = (CloseHour - OpenHour) * 60;

    async Task EnsureAdminAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole("Admin")) throw new UnauthorizedAccessException("Только для администратора");
    }

 
    public async Task<List<WorkloadAppointment>> GetAppointmentsAsync(DateTime from, DateTime to)
    {
        await EnsureAdminAsync();
        var list = new List<WorkloadAppointment>();
        await using var cmd = db.CreateCommand(
            @"SELECT o.id, o.employee_id, o.appointment_date,
                     COALESCE(SUM(s.duration_minutes), 60),
                     COALESCE(u.name, '—'),
                     COALESCE(string_agg(s.name, ', ' ORDER BY od.id), ''),
                     COALESCE(o.total_price, 0)
              FROM orders o
              LEFT JOIN users u ON u.id = o.user_id
              LEFT JOIN order_details od ON od.order_id = o.id
              LEFT JOIN services s ON s.id = od.service_id
              WHERE o.employee_id IS NOT NULL
                AND o.appointment_date >= @from AND o.appointment_date < @to
              GROUP BY o.id, o.employee_id, o.appointment_date, u.name, o.total_price
              ORDER BY o.appointment_date");
        cmd.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Timestamp) { Value = from });
        cmd.Parameters.Add(new NpgsqlParameter("to", NpgsqlDbType.Timestamp) { Value = to });
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var start = r.GetDateTime(2);
            list.Add(new WorkloadAppointment(
                r.GetInt64(0), r.GetInt64(1), start,
                start.AddMinutes(Convert.ToDouble(r.GetValue(3))),
                r.GetString(4), r.GetString(5), r.GetDecimal(6)));
        }
        return list;
    }

   
    public static int BusyMinutes(IEnumerable<WorkloadAppointment> appointments, DateTime day)
    {
        var open = day.Date.AddHours(OpenHour);
        var close = day.Date.AddHours(CloseHour);
        double minutes = 0;
        foreach (var a in appointments)
        {
            var s = a.Start < open ? open : a.Start;
            var e = a.End > close ? close : a.End;
            if (e > s) minutes += (e - s).TotalMinutes;
        }
        return (int)Math.Round(minutes);
    }
}
