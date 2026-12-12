using Microsoft.AspNetCore.Components.Authorization;
using Npgsql;

namespace yt.Services;

public record DiscountRow(long Id, string Name, decimal Percent, string? Conditions, long OrdersCount, bool IsSystem);
public record DiscountInput(long? Id, string Name, decimal Percent, string? Conditions);

// Управление скидками для администратора
public class DiscountService(NpgsqlDataSource db, AuthenticationStateProvider auth)
{
    // Эти скидки применяются автоматически при записи клиента (см. OrderService):
    // их нельзя удалять и переименовывать, можно менять только процент и условия.
    static readonly string[] SystemNames = { OrderService.FirstVisit, OrderService.Birthday, OrderService.Morning };

    async Task EnsureAdminAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole("Admin")) throw new UnauthorizedAccessException("Только для администратора");
    }

    public async Task<List<DiscountRow>> GetAllAsync()
    {
        await EnsureAdminAsync();
        var list = new List<DiscountRow>();
        await using var cmd = db.CreateCommand(
            @"SELECT d.id, d.name, d.percent, d.conditions,
                     (SELECT count(*) FROM orders o WHERE o.discount_id = d.id)
              FROM discounts d ORDER BY d.id");
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var name = r.GetString(1);
            list.Add(new DiscountRow(r.GetInt64(0), name, r.GetDecimal(2),
                r.IsDBNull(3) ? null : r.GetString(3), r.GetInt64(4), SystemNames.Contains(name)));
        }
        return list;
    }

    public async Task<(bool Ok, string? Error)> SaveAsync(DiscountInput d)
    {
        await EnsureAdminAsync();

        var name = d.Name.Trim();
        var conditions = string.IsNullOrWhiteSpace(d.Conditions) ? null : d.Conditions.Trim();
        var percent = Math.Round(d.Percent, 2);

        if (name.Length == 0 || name.Length > 100) return (false, "Название: от 1 до 100 символов.");
        if (percent < 0 || percent > 100) return (false, "Процент скидки: от 0 до 100.");

        await using var conn = await db.OpenConnectionAsync();

        if (d.Id is { } id)
        {
            string? oldName;
            await using (var get = new NpgsqlCommand("SELECT name FROM discounts WHERE id = @id", conn))
            {
                get.Parameters.AddWithValue("id", id);
                oldName = await get.ExecuteScalarAsync() as string;
            }
            if (oldName is null) return (false, "Скидка не найдена (возможно, её уже удалили).");
            if (SystemNames.Contains(oldName) && name != oldName)
                return (false, $"Скидку «{oldName}» нельзя переименовать: она применяется автоматически при записи.");
        }

        await using (var dup = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM discounts WHERE lower(name) = lower(@n) AND id IS DISTINCT FROM @id)", conn))
        {
            dup.Parameters.AddWithValue("n", name);
            dup.Parameters.Add(new NpgsqlParameter("id", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)d.Id ?? DBNull.Value });
            if ((bool)(await dup.ExecuteScalarAsync())!) return (false, "Скидка с таким названием уже есть.");
        }

        if (d.Id is null)
        {
            // В базе последовательность могла отстать от вставленных вручную id
            await using (var fix = new NpgsqlCommand(
                "SELECT setval(pg_get_serial_sequence('discounts', 'id'), COALESCE((SELECT MAX(id) FROM discounts), 0) + 1, false)", conn))
                await fix.ExecuteScalarAsync();

            await using var ins = new NpgsqlCommand(
                "INSERT INTO discounts (name, percent, conditions) VALUES (@n, @p, @c)", conn);
            ins.Parameters.AddWithValue("n", name);
            ins.Parameters.AddWithValue("p", percent);
            ins.Parameters.Add(new NpgsqlParameter("c", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)conditions ?? DBNull.Value });
            await ins.ExecuteNonQueryAsync();
        }
        else
        {
            await using var up = new NpgsqlCommand(
                "UPDATE discounts SET name = @n, percent = @p, conditions = @c WHERE id = @id", conn);
            up.Parameters.AddWithValue("n", name);
            up.Parameters.AddWithValue("p", percent);
            up.Parameters.Add(new NpgsqlParameter("c", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)conditions ?? DBNull.Value });
            up.Parameters.AddWithValue("id", d.Id.Value);
            if (await up.ExecuteNonQueryAsync() != 1) return (false, "Скидка не найдена (возможно, её уже удалили).");
        }
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> DeleteAsync(long id)
    {
        await EnsureAdminAsync();
        await using var conn = await db.OpenConnectionAsync();

        await using (var get = new NpgsqlCommand("SELECT name FROM discounts WHERE id = @id", conn))
        {
            get.Parameters.AddWithValue("id", id);
            if (await get.ExecuteScalarAsync() is string name && SystemNames.Contains(name))
                return (false, $"Скидку «{name}» нельзя удалить: она применяется автоматически при записи.");
        }

        // В заказах с этой скидкой поле discount_id станет пустым (ON DELETE SET NULL), суммы не меняются
        await using var cmd = new NpgsqlCommand("DELETE FROM discounts WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync() == 1 ? (true, null) : (false, "Скидка не найдена.");
    }
}
