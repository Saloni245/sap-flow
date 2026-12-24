using Hangfire;
using Hangfire.Dashboard;
using Hangfire.SqlServer;
using Microsoft.EntityFrameworkCore;
using SapProject.Data;
using SapProject.Jobs;
using SapProject.Services;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
                       ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection não configurada.");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(connectionString));

builder.Services.AddHangfire(config => config
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UseSqlServerStorage(connectionString));

builder.Services.AddHangfireServer();

builder.Services.AddTransient<SapCsrfDelegatingHandler>();
builder.Services.AddHttpClient<SapODataClient>(client =>
{
    var baseUrl = builder.Configuration["SapGateway:BaseUrl"] ?? "http://localhost:5100";
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(30);
}).AddHttpMessageHandler<SapCsrfDelegatingHandler>();

builder.Services.AddHttpClient<GeminiOrderParserService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(60);
});

builder.Services.AddScoped<PdfExtractorService>();
builder.Services.AddScoped<OrderProcessingService>();
builder.Services.AddScoped<SapIntegrationJobs>();

builder.Services.AddRazorPages();

var app = builder.Build();

// Ensure database schema & seed data exist on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
    await DbSeeder.SeedAsync(db);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseRouting();
app.UseAuthorization();

app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = [new AllowAllHangfireDashboardFilter()]
});

RecurringJob.AddOrUpdate<SapIntegrationJobs>(
    "fefo-stock-check",
    job => job.VerificarEstoqueFefoAsync(),
    "*/15 * * * *");

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.Run();

public class AllowAllHangfireDashboardFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context) => true;
}

public partial class Program { }
