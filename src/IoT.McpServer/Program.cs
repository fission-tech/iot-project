using IoT.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

var builder=Host.CreateApplicationBuilder(new HostApplicationBuilderSettings {ContentRootPath=AppContext.BaseDirectory});
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o=>o.LogToStandardErrorThreshold=LogLevel.Trace);
var database=Environment.GetEnvironmentVariable("IOT_DATA_CONNECTION") ??
    throw new InvalidOperationException("IOT_DATA_CONNECTION must be a SELECT-only database connection.");
builder.Services.AddSingleton(new HttpClient {BaseAddress=new Uri("http://127.0.0.1:15300"),Timeout=TimeSpan.FromSeconds(5)});
builder.Services.AddSingleton(s=>new TelemetryQueries(s.GetRequiredService<HttpClient>(),database));
builder.Services.AddSingleton(new DocumentSearch(database));
builder.Services.AddSingleton(s=>new PeriodQueries(s.GetRequiredService<TelemetryQueries>(),new SensingQueries(s.GetRequiredService<HttpClient>(),database),database));
builder.Services.AddSingleton(s=>new AnalysisQueries(s.GetRequiredService<TelemetryQueries>(),database));
builder.Services.AddSingleton(s=>new CalculationQueries(s.GetRequiredService<TelemetryQueries>(),database));
builder.Services.AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly();
await builder.Build().RunAsync();
