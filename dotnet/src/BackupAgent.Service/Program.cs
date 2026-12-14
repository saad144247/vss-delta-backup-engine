using BackupAgent.Service.Data;
using BackupAgent.Service.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<CatalogRepository>();
builder.Services.AddSingleton<NativeEngineBridge>();
builder.Services.AddSingleton<BackupSchedulerWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BackupSchedulerWorker>());
builder.Services.AddControllers();

var app = builder.Build();

var catalog = app.Services.GetRequiredService<CatalogRepository>();
await catalog.InitializeAsync();

app.MapControllers();
app.Run();