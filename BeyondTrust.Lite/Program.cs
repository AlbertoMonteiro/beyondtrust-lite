using BeyondTrust.Lite;
using BeyondTrust.Lite.Faults;
using BeyondTrust.Lite.State;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
StartupGuard.EnsureAllowed(builder.Environment, builder.Configuration);

builder.Services.Configure<LiteOptions>(builder.Configuration.GetSection(LiteOptions.Section));
builder.Services.PostConfigure<LiteOptions>(options =>
{
    options.SeedPath = Path.GetFullPath(options.SeedPath, builder.Environment.ContentRootPath);
    options.DatabasePath = Path.GetFullPath(options.DatabasePath, builder.Environment.ContentRootPath);
});
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.PropertyNamingPolicy = null);
builder.Services.AddDbContextFactory<LiteDbContext>((services, options) => options.UseSqlite(
    LiteDatabase.ConnectionString(services.GetRequiredService<IOptions<LiteOptions>>().Value.DatabasePath)));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LiteStore>();
builder.Services.AddSingleton<FaultRegistry>();
builder.Services.AddLiteDocs();

var app = builder.Build();
app.Services.GetRequiredService<LiteStore>(); // An invalid seed or database fails the startup, not the first request.
app.MapLite();
app.Run();
