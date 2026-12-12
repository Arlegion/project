using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace yt.Services;

public record AppUser(long Id, string Login, string Name, string? Email);
public record StaffUser(long Id, string Login, string Name, bool IsAdmin);

public class UserService(NpgsqlDataSource db)
{
    public async Task<(bool Ok, string? Error)> RegisterAsync(
        string login, string name, string email, string phone, DateOnly? birthDate, string hash)
    {
        try
        {
            await using var cmd = db.CreateCommand(
                @"INSERT INTO users (login, name, email, password_hash, phone_number, birth_date)
                  VALUES (@login, @name, @email, @hash, @phone, @birth)");
            cmd.Parameters.AddWithValue("login", login.Trim());
            cmd.Parameters.AddWithValue("name", name.Trim());
            cmd.Parameters.AddWithValue("email", email.Trim().ToLowerInvariant());
            cmd.Parameters.AddWithValue("hash", hash);
            cmd.Parameters.AddWithValue("phone", phone.Trim());
            cmd.Parameters.Add(new NpgsqlParameter("birth", NpgsqlTypes.NpgsqlDbType.Date)
                { Value = (object?)birthDate ?? DBNull.Value });
            await cmd.ExecuteNonQueryAsync();
            return (true, null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            var c = ex.ConstraintName ?? "";
            return (false, c.Contains("email") ? "Этот email уже зарегистрирован"
                         : c.Contains("phone") ? "Этот номер телефона уже зарегистрирован"
                         : "Этот логин уже занят");
        }
    }

    public async Task<string?> CheckAvailableAsync(string login, string email, string phone)
    {
        await using var cmd = db.CreateCommand(
            @"SELECT COALESCE(lower(email) = @email, false),
                     COALESCE(phone_number = @phone, false),
                     COALESCE(login = @login, false)
              FROM users
              WHERE login = @login OR lower(email) = @email OR phone_number = @phone");
        cmd.Parameters.AddWithValue("login", login.Trim());
        cmd.Parameters.AddWithValue("email", email.Trim().ToLowerInvariant());
        cmd.Parameters.AddWithValue("phone", phone.Trim());
        bool e = false, p = false, l = false;
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) { e |= r.GetBoolean(0); p |= r.GetBoolean(1); l |= r.GetBoolean(2); }
        return e ? "Этот email уже зарегистрирован"
             : p ? "Этот номер телефона уже зарегистрирован"
             : l ? "Этот логин уже занят" : null;
    }

    public async Task<AppUser?> LoginAsync(string login, string password)
    {
        await using var cmd = db.CreateCommand(
            "SELECT id, login, name, password_hash, email FROM users WHERE login = @login");
        cmd.Parameters.AddWithValue("login", login.Trim());
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;

        var hash = r.GetString(3);
        return SafeVerify(password, hash)
            ? new AppUser(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(4) ? null : r.GetString(4))
            : null;
    }

   
    public async Task<StaffUser?> LoginStaffAsync(string login, string password)
    {
        long id; string dbLogin, name, hash, title;
        await using (var cmd = db.CreateCommand(
            @"SELECT e.id, e.login, e.name, COALESCE(e.password_hash, ''), COALESCE(p.title, '')
              FROM employees e
              LEFT JOIN professions p ON p.id = e.profession_id
              WHERE lower(e.login) = lower(@login) AND e.dismissed_at IS NULL
              ORDER BY (e.login = @login) DESC
              LIMIT 1"))
        {
            cmd.Parameters.AddWithValue("login", login.Trim());
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return null;
            id = r.GetInt64(0); dbLogin = r.GetString(1); name = r.GetString(2);
            hash = r.GetString(3); title = r.GetString(4);
        }

        if (hash.StartsWith("$2"))
        {
            if (!SafeVerify(password, hash)) return null;
        }
        else
        {
            // Сотрудник, добавленный в базу вручную: пароль лежит в открытом виде.
            // Пускаем по нему и сразу заменяем на безопасный хэш.
            if (hash.Length == 0 || !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(hash), Encoding.UTF8.GetBytes(password)))
                return null;

            await using var up = db.CreateCommand(
                "UPDATE employees SET password_hash = @new WHERE id = @id AND password_hash = @old");
            up.Parameters.AddWithValue("new", BCrypt.Net.BCrypt.HashPassword(password));
            up.Parameters.AddWithValue("id", id);
            up.Parameters.AddWithValue("old", hash);
            await up.ExecuteNonQueryAsync();
        }

        var isAdmin = title.StartsWith("админ", StringComparison.OrdinalIgnoreCase);
        return new StaffUser(id, dbLogin, name, isAdmin);
    }

 
    static bool SafeVerify(string password, string hash)
    {
        try { return BCrypt.Net.BCrypt.Verify(password, hash); }
        catch { return false; }
    }
}
