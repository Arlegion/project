using Npgsql;

namespace yt.Services;

// Небольшие автоматические изменения структуры базы при запуске приложения
public static class SchemaUpdater
{
    static readonly string[] Statements =
    {
        // Признак «услуга скрыта от клиентов»
        "ALTER TABLE services ADD COLUMN IF NOT EXISTS is_hidden boolean NOT NULL DEFAULT false",

        // Даты работы сотрудника: начало (фиксируется при добавлении) и увольнение (при удалении сотрудник не стирается из базы,
        // чтобы его заказы сохранились)
        "ALTER TABLE employees ADD COLUMN IF NOT EXISTS hired_at date NOT NULL DEFAULT CURRENT_DATE",
        "ALTER TABLE employees ADD COLUMN IF NOT EXISTS dismissed_at date",

        // Фото клиентов (для будущего подбора причёски по фото). Сами файлы лежат в App_Data/photos.
        @"CREATE TABLE IF NOT EXISTS user_photos (
            id            uuid PRIMARY KEY,
            user_id       bigint NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            original_name varchar(255),
            width         integer NOT NULL,
            height        integer NOT NULL,
            size_bytes    integer NOT NULL,
            sha256        varchar(64) NOT NULL,
            brightness    double precision,
            sharpness     double precision,
            warnings      text,
            created_at    timestamp NOT NULL DEFAULT now(),
            UNIQUE (user_id, sha256)
        )",

        // Результат анализа лица по фото клиента (одна запись на фото)
        @"CREATE TABLE IF NOT EXISTS face_analyses (
            id          uuid PRIMARY KEY,
            photo_id    uuid NOT NULL UNIQUE REFERENCES user_photos(id) ON DELETE CASCADE,
            user_id     bigint NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            status      varchar(20) NOT NULL,
            face_shape  varchar(30),
            confidence  double precision,
            result_json jsonb NOT NULL,
            model       varchar(100),
            created_at  timestamp NOT NULL DEFAULT now()
        )",

        // Подборка стрижек от ИИ по фото клиента (одна запись на фото)
        @"CREATE TABLE IF NOT EXISTS hairstyle_advice (
            photo_id    uuid PRIMARY KEY REFERENCES user_photos(id) ON DELETE CASCADE,
            user_id     bigint NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            result_json jsonb NOT NULL,
            model       varchar(100),
            created_at  timestamp NOT NULL DEFAULT now()
        )"
    };

    public static async Task RunAsync(IServiceProvider services)
    {
        var log = services.GetRequiredService<ILoggerFactory>().CreateLogger("SchemaUpdater");
        var db = services.GetRequiredService<NpgsqlDataSource>();
        foreach (var sql in Statements)
        {
            try
            {
                await using var cmd = db.CreateCommand(sql);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Не удалось обновить структуру базы данных");
            }
        }
    }
}
