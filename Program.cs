using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Npgsql;
using yt.Components;
using yt.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthorization();
builder.Services.AddAuthentication("Cookies")
    .AddCookie("Cookies", o =>
    {
        o.LoginPath = "/login";
        o.AccessDeniedPath = "/denied";
        o.ExpireTimeSpan = TimeSpan.FromDays(7);
        o.SlidingExpiration = true;

        // Если сотрудник удалён (или его записи нет), его вход перестаёт действовать сразу, а не через 7 дней
        o.Events.OnValidatePrincipal = async ctx =>
        {
            var raw = ctx.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (raw is null || !raw.StartsWith("staff-") || !long.TryParse(raw["staff-".Length..], out var staffId)) return;
            try
            {
                var db = ctx.HttpContext.RequestServices.GetRequiredService<NpgsqlDataSource>();
                await using var cmd = db.CreateCommand("SELECT dismissed_at IS NOT NULL FROM employees WHERE id = @id");
                cmd.Parameters.AddWithValue("id", staffId);
                var dismissed = await cmd.ExecuteScalarAsync();
                if (dismissed is null || dismissed is true)
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync("Cookies");
                }
            }
            catch (Exception) { /* база временно недоступна: не выходим из системы */ }
        };
    });

builder.Services.AddSingleton(NpgsqlDataSource.Create(
    builder.Configuration.GetConnectionString("Default")!));
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<ServiceCatalog>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<AdminOrderService>();
builder.Services.AddScoped<WorkloadService>();
builder.Services.AddScoped<StaffService>();
builder.Services.AddScoped<ServiceEditor>();
builder.Services.AddScoped<ClientService>();
builder.Services.AddScoped<DiscountService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<CabinetService>();
builder.Services.AddScoped<StaffCabinetService>();
builder.Services.AddScoped<MasterScheduleService>();
builder.Services.AddSingleton<PhotoStore>();
builder.Services.AddSingleton<PhotoProcessor>();
builder.Services.AddScoped<PhotoService>();
builder.Services.AddHttpClient<QwenClient>(c => c.Timeout = TimeSpan.FromSeconds(90));
builder.Services.AddTransient<IFaceAnalyzer, QwenFaceAnalyzer>();
builder.Services.AddTransient<IHairstyleAdvisor, QwenHairstyleAdvisor>();
builder.Services.AddScoped<FaceAnalysisService>();
builder.Services.AddSingleton<HairstyleExpert>();
builder.Services.AddScoped<HairstyleAdviceService>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<EmailService>();
builder.Services.AddSingleton<RegistrationVerifier>();
builder.Services.AddSingleton<LoginVerifier>();

var app = builder.Build();


await SchemaUpdater.RunAsync(app.Services);
await AdminSeeder.RunAsync(app.Services);   

if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error");

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapPost("/logout", async (HttpContext ctx) =>
{
    await ctx.SignOutAsync("Cookies");
    return Results.Redirect("/");
});

// Фото клиента: файл отдаётся только его владельцу (папка клиента определяется по его id из cookie)
app.MapGet("/photos/{id:guid}", (Guid id, bool? thumb, HttpContext ctx, PhotoStore store) =>
{
    if (!ctx.User.IsInRole("User") ||
        !long.TryParse(ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
        return Results.Forbid();

    var stream = store.OpenRead(userId, id, thumb == true);
    if (stream is null) return Results.NotFound();

    ctx.Response.Headers.CacheControl = "private, max-age=3600";
    return Results.File(stream, "image/jpeg");
}).RequireAuthorization();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();
app.Run();
