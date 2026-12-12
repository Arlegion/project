using Npgsql;

namespace yt.Services;


public static class AdminSeeder
{
    public static async Task RunAsync(IServiceProvider services)
    {
        var cfg = services.GetRequiredService<IConfiguration>();
        var log = services.GetRequiredService<ILoggerFactory>().CreateLogger("AdminSeeder");
        var db = services.GetRequiredService<NpgsqlDataSource>();

        var login = cfg["AdminSeed:Login"]?.Trim();
        var password = cfg["AdminSeed:Password"];
        var name = string.IsNullOrWhiteSpace(cfg["AdminSeed:Name"]) ? "Администратор" : cfg["AdminSeed:Name"]!.Trim();
        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(password)) return;

        try
        {
            await using var conn = await db.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();

            foreach (var table in new[] { "professions", "employees" })
            {
                await using var fix = new NpgsqlCommand(
                    $"SELECT setval(pg_get_serial_sequence('{table}', 'id'), COALESCE((SELECT MAX(id) FROM {table}), 0) + 1, false)", conn, tx);
                await fix.ExecuteScalarAsync();
            }

            long professionId;
            await using (var cmd = new NpgsqlCommand(
                "SELECT id FROM professions WHERE lower(title) LIKE 'админ%' LIMIT 1", conn, tx))
            {
                var found = await cmd.ExecuteScalarAsync();
                if (found is long id) professionId = id;
                else
                {
                    await using var ins = new NpgsqlCommand(
                        "INSERT INTO professions (title) VALUES ('администратор') RETURNING id", conn, tx);
                    professionId = (long)(await ins.ExecuteScalarAsync())!;
                }
            }

            var hash = BCrypt.Net.BCrypt.HashPassword(password);
            string? existing;
            await using (var cmd = new NpgsqlCommand("SELECT password_hash FROM employees WHERE login = @l", conn, tx))
            {
                cmd.Parameters.AddWithValue("l", login);
                existing = (string?)await cmd.ExecuteScalarAsync();
            }

            if (existing is null)
            {
                await using var ins = new NpgsqlCommand(
                    "INSERT INTO employees (profession_id, login, name, password_hash) VALUES (@p, @l, @n, @h)", conn, tx);
                ins.Parameters.AddWithValue("p", professionId);
                ins.Parameters.AddWithValue("l", login);
                ins.Parameters.AddWithValue("n", name);
                ins.Parameters.AddWithValue("h", hash);
                await ins.ExecuteNonQueryAsync();
                log.LogInformation("Создан администратор {Login}", login);
            }
            else if (!existing.StartsWith("$2"))
            {
         
                await using var upd = new NpgsqlCommand(
                    "UPDATE employees SET password_hash = @h, profession_id = @p WHERE login = @l", conn, tx);
                upd.Parameters.AddWithValue("h", hash);
                upd.Parameters.AddWithValue("p", professionId);
                upd.Parameters.AddWithValue("l", login);
                await upd.ExecuteNonQueryAsync();
                log.LogInformation("Обновлён пароль администратора {Login}", login);
            }

            await tx.CommitAsync();
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Не удалось создать администратора");
        }
    }
}
