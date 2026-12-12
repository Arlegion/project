using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Npgsql;
using NpgsqlTypes;

namespace yt.Services;

// HiredOn — дата начала работы (ставится при добавлении), DismissedOn — дата удаления (пусто, пока сотрудник работает)
public record StaffRow(long Id, string Login, string Name, string Profession, bool IsAdmin, decimal Markup,
    DateOnly HiredOn, DateOnly? DismissedOn, long UpcomingOrders, long TotalOrders);
public record EditStaff(long Id, string Name, decimal Markup, DateOnly HiredOn);
public record ProfessionItem(long Id, string Title);

public record NewStaff(bool IsAdmin, string Login, string Name, string Password, long? ProfessionId, decimal Markup);


public class StaffService(NpgsqlDataSource db, AuthenticationStateProvider auth)
{
    async Task EnsureAdminAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole("Admin")) throw new UnauthorizedAccessException("Только для администратора");
    }

 
    public async Task<List<StaffRow>> GetStaffAsync()
    {
        await EnsureAdminAsync();
        var list = new List<StaffRow>();
        await using var cmd = db.CreateCommand(
            @"SELECT e.id, e.login, e.name, COALESCE(p.title, '—'),
                     COALESCE(lower(p.title) LIKE 'админ%', false), e.price_markup,
                     e.hired_at, e.dismissed_at,
                     (SELECT count(*) FROM orders o WHERE o.employee_id = e.id AND o.appointment_date > @now),
                     (SELECT count(*) FROM orders o WHERE o.employee_id = e.id)
              FROM employees e
              LEFT JOIN professions p ON p.id = e.profession_id
              ORDER BY (e.dismissed_at IS NOT NULL), 5 DESC, e.name");
        cmd.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.Timestamp) { Value = DateTime.Now });
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new StaffRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.GetBoolean(4), r.GetDecimal(5),
                r.GetFieldValue<DateOnly>(6),
                r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7),
                r.GetInt64(8), r.GetInt64(9)));
        return list;
    }

    public async Task<List<ProfessionItem>> GetMasterProfessionsAsync()
    {
        await EnsureAdminAsync();
        var list = new List<ProfessionItem>();
        await using var cmd = db.CreateCommand(
            "SELECT id, title FROM professions WHERE lower(title) NOT LIKE 'админ%' ORDER BY title");
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(new ProfessionItem(r.GetInt64(0), r.GetString(1)));
        return list;
    }

    public async Task<(bool Ok, string? Error)> AddAsync(NewStaff s)
    {
        await EnsureAdminAsync();

        var login = s.Login.Trim();
        var name = s.Name.Trim();
        if (login.Length < 3 || login.Length > 50) return (false, "Логин: 3–50 символов.");
        if (name.Length == 0 || name.Length > 100) return (false, "Введите имя (до 100 символов).");
        if (s.Password.Length < 6) return (false, "Пароль минимум 6 символов.");
        if (!s.IsAdmin && s.Markup < 0) return (false, "Наценка не может быть отрицательной.");

        try
        {
            await using var conn = await db.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();

           
            await using (var chk = new NpgsqlCommand(
                @"SELECT EXISTS (SELECT 1 FROM employees WHERE lower(login) = lower(@l))
                      OR EXISTS (SELECT 1 FROM users WHERE lower(login) = lower(@l))", conn, tx))
            {
                chk.Parameters.AddWithValue("l", login);
                if ((bool)(await chk.ExecuteScalarAsync())!) return (false, "Этот логин уже занят.");
            }

       
            foreach (var table in new[] { "professions", "employees" })
            {
                await using var fix = new NpgsqlCommand(
                    $"SELECT setval(pg_get_serial_sequence('{table}', 'id'), COALESCE((SELECT MAX(id) FROM {table}), 0) + 1, false)", conn, tx);
                await fix.ExecuteScalarAsync();
            }

            long professionId;
            decimal markup;
            if (s.IsAdmin)
            {
                markup = 0;
                await using var find = new NpgsqlCommand(
                    "SELECT id FROM professions WHERE lower(title) LIKE 'админ%' ORDER BY id LIMIT 1", conn, tx);
                if (await find.ExecuteScalarAsync() is long id) professionId = id;
                else
                {
                    await using var ins = new NpgsqlCommand(
                        "INSERT INTO professions (title) VALUES ('администратор') RETURNING id", conn, tx);
                    professionId = (long)(await ins.ExecuteScalarAsync())!;
                }
            }
            else
            {
                if (s.ProfessionId is not { } pid) return (false, "Выберите профессию мастера.");
                await using var find = new NpgsqlCommand(
                    "SELECT 1 FROM professions WHERE id = @p AND lower(title) NOT LIKE 'админ%'", conn, tx);
                find.Parameters.AddWithValue("p", pid);
                if (await find.ExecuteScalarAsync() is null) return (false, "Профессия не найдена.");
                professionId = pid;
                markup = Math.Round(s.Markup, 2);
            }

            await using (var ins = new NpgsqlCommand(
                @"INSERT INTO employees (profession_id, login, name, password_hash, price_markup, hired_at)
                  VALUES (@p, @l, @n, @h, @m, @hd)", conn, tx))
            {
                // Дата добавления = дата начала работы
                ins.Parameters.Add(new NpgsqlParameter("hd", NpgsqlDbType.Date) { Value = DateOnly.FromDateTime(DateTime.Today) });
                ins.Parameters.AddWithValue("p", professionId);
                ins.Parameters.AddWithValue("l", login);
                ins.Parameters.AddWithValue("n", name);
                ins.Parameters.AddWithValue("h", BCrypt.Net.BCrypt.HashPassword(s.Password));
                ins.Parameters.AddWithValue("m", markup);
                await ins.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            return (true, null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return (false, "Этот логин уже занят.");
        }
    }

    long CurrentStaffId(System.Security.Claims.ClaimsPrincipal user)
    {
        var raw = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return raw is not null && raw.StartsWith("staff-") && long.TryParse(raw["staff-".Length..], out var id) ? id : -1;
    }

    // Изменение данных сотрудника: имя, наценка (для мастера) и дата начала работы
    public async Task<(bool Ok, string? Error)> UpdateAsync(EditStaff e)
    {
        await EnsureAdminAsync();

        var name = e.Name.Trim();
        if (name.Length == 0 || name.Length > 100) return (false, "Введите имя (до 100 символов).");
        if (e.Markup < 0) return (false, "Наценка не может быть отрицательной.");
        if (e.HiredOn > DateOnly.FromDateTime(DateTime.Today)) return (false, "Дата начала работы не может быть в будущем.");

        await using var conn = await db.OpenConnectionAsync();
        bool isAdmin; DateOnly? dismissed;
        await using (var get = new NpgsqlCommand(
            @"SELECT COALESCE(lower(p.title) LIKE 'админ%', false), e.dismissed_at
              FROM employees e LEFT JOIN professions p ON p.id = e.profession_id WHERE e.id = @id", conn))
        {
            get.Parameters.AddWithValue("id", e.Id);
            await using var r = await get.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return (false, "Сотрудник не найден.");
            isAdmin = r.GetBoolean(0);
            dismissed = r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1);
        }
        if (dismissed is { } d && e.HiredOn > d) return (false, "Дата начала работы не может быть позже даты удаления.");

        await using var up = new NpgsqlCommand(
            @"UPDATE employees SET name = @n, hired_at = @h,
                     price_markup = CASE WHEN @adm THEN price_markup ELSE @m END
              WHERE id = @id", conn);
        up.Parameters.AddWithValue("n", name);
        up.Parameters.Add(new NpgsqlParameter("h", NpgsqlDbType.Date) { Value = e.HiredOn });
        up.Parameters.AddWithValue("adm", isAdmin);
        up.Parameters.AddWithValue("m", Math.Round(e.Markup, 2));
        up.Parameters.AddWithValue("id", e.Id);
        await up.ExecuteNonQueryAsync();
        return (true, null);
    }

    // «Удаление» сотрудника: фиксируется дата удаления, вход и запись к нему закрываются.
    // Сама запись о сотруднике и все его заказы остаются в базе.
    public async Task<(bool Ok, string? Error)> DismissAsync(long id)
    {
        await EnsureAdminAsync();
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (CurrentStaffId(user) == id) return (false, "Нельзя удалить самого себя.");

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        bool isAdmin; bool already;
        await using (var get = new NpgsqlCommand(
            @"SELECT COALESCE(lower(p.title) LIKE 'админ%', false), e.dismissed_at IS NOT NULL
              FROM employees e LEFT JOIN professions p ON p.id = e.profession_id
              WHERE e.id = @id FOR UPDATE OF e", conn, tx))
        {
            get.Parameters.AddWithValue("id", id);
            await using var r = await get.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return (false, "Сотрудник не найден.");
            isAdmin = r.GetBoolean(0);
            already = r.GetBoolean(1);
        }
        if (already) return (false, "Сотрудник уже удалён.");

        if (isAdmin)
        {
            await using var cnt = new NpgsqlCommand(
                @"SELECT count(*) FROM employees e JOIN professions p ON p.id = e.profession_id
                  WHERE lower(p.title) LIKE 'админ%' AND e.dismissed_at IS NULL", conn, tx);
            if ((long)(await cnt.ExecuteScalarAsync())! <= 1)
                return (false, "Нельзя удалить единственного администратора.");
        }

        await using (var up = new NpgsqlCommand("UPDATE employees SET dismissed_at = @d WHERE id = @id", conn, tx))
        {
            up.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Date) { Value = DateOnly.FromDateTime(DateTime.Today) });
            up.Parameters.AddWithValue("id", id);
            await up.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
        return (true, null);
    }

    // Вернуть удалённого сотрудника в штат: дата начала работы остаётся прежней
    public async Task<bool> RestoreAsync(long id)
    {
        await EnsureAdminAsync();
        await using var cmd = db.CreateCommand("UPDATE employees SET dismissed_at = NULL WHERE id = @id AND dismissed_at IS NOT NULL");
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync() == 1;
    }
}
