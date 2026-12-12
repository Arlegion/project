    using Microsoft.AspNetCore.Components.Authorization;
    using Npgsql;

    namespace yt.Services;


    public record ServiceInput(long? Id, string Name, string? Description, decimal Price, int Duration, List<long> ProfessionIds);


    public class ServiceEditor(NpgsqlDataSource db, AuthenticationStateProvider auth)
    {
        public const int MinDuration = 5;
        public const int MaxDuration = WorkloadService.WorkMinutesPerDay;   
        public const decimal MaxPrice = 99_999_999.99m;                    

        async Task EnsureAdminAsync()
        {
            var user = (await auth.GetAuthenticationStateAsync()).User;
            if (!user.IsInRole("Admin")) throw new UnauthorizedAccessException("Только для администратора");
        }

        // Скрыть услугу от клиентов или вернуть её в список. Уже созданные записи не меняются.
        public async Task<bool> SetHiddenAsync(long id, bool hidden)
        {
            await EnsureAdminAsync();
            await using var cmd = db.CreateCommand("UPDATE services SET is_hidden = @h WHERE id = @id");
            cmd.Parameters.AddWithValue("h", hidden);
            cmd.Parameters.AddWithValue("id", id);
            return await cmd.ExecuteNonQueryAsync() == 1;
        }

        public async Task<(bool Ok, string? Error)> SaveAsync(ServiceInput s)
        {
            await EnsureAdminAsync();

            var name = s.Name.Trim();
            var description = string.IsNullOrWhiteSpace(s.Description) ? null : s.Description.Trim();
            var price = Math.Round(s.Price, 2);
            var professionIds = s.ProfessionIds.Distinct().ToArray();

            if (name.Length == 0 || name.Length > 150) return (false, "Название: от 1 до 150 символов.");
            if (price < 0 || price > MaxPrice) return (false, "Цена должна быть от 0 до 99 999 999,99.");
            if (s.Duration < MinDuration || s.Duration > MaxDuration)
                return (false, $"Длительность: от {MinDuration} до {MaxDuration} минут (рабочий день {WorkloadService.OpenHour}:00–{WorkloadService.CloseHour}:00).");
            if (professionIds.Length == 0) return (false, "Выберите хотя бы одну профессию, которая выполняет услугу.");

            await using var conn = await db.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();

 
            await using (var chk = new NpgsqlCommand(
                "SELECT count(*) FROM professions WHERE id = ANY(@ids) AND lower(title) NOT LIKE 'админ%'", conn, tx))
            {
                chk.Parameters.AddWithValue("ids", professionIds);
                if ((long)(await chk.ExecuteScalarAsync())! != professionIds.Length)
                    return (false, "Одна из выбранных профессий не найдена.");
            }

  
            await using (var dup = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM services WHERE lower(name) = lower(@n) AND id IS DISTINCT FROM @id)", conn, tx))
            {
                dup.Parameters.AddWithValue("n", name);
                dup.Parameters.Add(new NpgsqlParameter("id", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)s.Id ?? DBNull.Value });
                if ((bool)(await dup.ExecuteScalarAsync())!) return (false, "Услуга с таким названием уже есть.");
            }

            long id;
            if (s.Id is { } existing)
            {
                await using var up = new NpgsqlCommand(
                    @"UPDATE services SET name = @n, description = @d, price = @p, duration_minutes = @m
                      WHERE id = @id", conn, tx);
                up.Parameters.AddWithValue("n", name);
                up.Parameters.Add(new NpgsqlParameter("d", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)description ?? DBNull.Value });
                up.Parameters.AddWithValue("p", price);
                up.Parameters.AddWithValue("m", s.Duration);
                up.Parameters.AddWithValue("id", existing);
                if (await up.ExecuteNonQueryAsync() != 1) return (false, "Услуга не найдена (возможно, её уже удалили).");
                id = existing;
            }
            else
            {
                await using var ins = new NpgsqlCommand(
                    @"INSERT INTO services (name, description, price, duration_minutes)
                      VALUES (@n, @d, @p, @m) RETURNING id", conn, tx);
                ins.Parameters.AddWithValue("n", name);
                ins.Parameters.Add(new NpgsqlParameter("d", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)description ?? DBNull.Value });
                ins.Parameters.AddWithValue("p", price);
                ins.Parameters.AddWithValue("m", s.Duration);
                id = (long)(await ins.ExecuteScalarAsync())!;
            }


            await using (var del = new NpgsqlCommand("DELETE FROM service_professions WHERE service_id = @s", conn, tx))
            {
                del.Parameters.AddWithValue("s", id);
                await del.ExecuteNonQueryAsync();
            }
            await using (var link = new NpgsqlCommand(
                "INSERT INTO service_professions (service_id, profession_id) SELECT @s, unnest(@ids)", conn, tx))
            {
                link.Parameters.AddWithValue("s", id);
                link.Parameters.AddWithValue("ids", professionIds);
                await link.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            return (true, null);
        }
    }
