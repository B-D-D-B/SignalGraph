using SovereignTrust.Conductor.ServiceHost;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
ServiceApplication.AddServices(builder.Services, builder.Configuration, builder.Environment);
var app = builder.Build();
ServiceApplication.Map(app);
await app.RunAsync();
