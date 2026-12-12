namespace yt.Components;

public record AdminMenuItem(string Title, string Description, string Icon, string? Href);

// Пункты главного меню администратора.
// Чтобы подключить новую функцию: создайте страницу и впишите её адрес в Href (null — пункт показывается как «Скоро»).
public static class AdminMenu
{
    public static readonly IReadOnlyList<AdminMenuItem> Items = new List<AdminMenuItem>
    {
        new("Заказы", "Просмотр, поиск, редактирование и удаление записей клиентов", "", "/admin/orders"),
        new("Загрузка мастеров", "График занятости мастеров по неделям и дням, записи на каждый день", "", "/admin/workload"),
        new("Услуги", "Прайс-лист, длительность услуг и профессии, которые их выполняют", "", "/admin/services"),
        new("Сотрудники", "Добавление мастеров и администраторов, список сотрудников", "", "/admin/staff"),
        new("Клиенты", "Просмотр, поиск, редактирование и удаление клиентов, история их записей", "", "/admin/clients"),
        new("Скидки", "Просмотр, добавление, изменение и удаление скидок", "", "/admin/discounts"),
        new("Отчёты", "Выручка за месяц и самые продаваемые услуги", "", "/admin/reports")
    };
}
