using System.Text.Json;
using Azure.Monitor.OpenTelemetry.Exporter;
using Julekalender.Dataverse;
using Julekalender.Domain;
using Julekalender.Functions.Security;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Azure.Functions.Worker.OpenTelemetry;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;

var builder = FunctionsApplication.CreateBuilder(args);
builder.ConfigureFunctionsWebApplication();

builder.Services.Configure<JsonOptions>(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
});


var config = builder.Configuration;
var calendarOptions = new CalendarOptions();
config.GetSection(CalendarOptions.SectionName).Bind(calendarOptions);

var environment = Environment.GetEnvironmentVariable("AZURE_FUNCTIONS_ENVIRONMENT")
                  ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                  ?? "Development";
var isProduction = environment.Equals("Production", StringComparison.OrdinalIgnoreCase);
var dataverseUrl = config["Dataverse:EnvironmentUrl"];
var mode = calendarOptions.Mode ?? "Mock";

if (mode.Equals("Mock", StringComparison.OrdinalIgnoreCase))
{
    if (isProduction)
    {
        throw new InvalidOperationException("Mock mode cannot run when AZURE_FUNCTIONS_ENVIRONMENT=Production.");
    }

    if (!string.IsNullOrWhiteSpace(dataverseUrl))
    {
        throw new InvalidOperationException("Mock mode cannot run when Dataverse:EnvironmentUrl is set.");
    }

    if (!calendarOptions.AllowMock)
    {
        throw new InvalidOperationException("Mock mode requires Calendar:AllowMock=true.");
    }
}
else if (!mode.Equals("Dataverse", StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException($"Unknown Calendar:Mode '{mode}'. Use Mock or Dataverse.");
}
else if (string.IsNullOrWhiteSpace(dataverseUrl))
{
    throw new InvalidOperationException("Dataverse mode requires Dataverse:EnvironmentUrl.");
}

builder.Services.Configure<CalendarOptions>(config.GetSection(CalendarOptions.SectionName));
builder.Services.Configure<DataverseOptions>(config.GetSection(DataverseOptions.SectionName));
builder.Services.AddSingleton(new RateLimiter());
builder.Services.AddSingleton(sp => new AdminAuth(config, mode.Equals("Mock", StringComparison.OrdinalIgnoreCase)));

if (mode.Equals("Mock", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton(calendarOptions);
    builder.Services.AddSingleton<MutableClock>();
    builder.Services.AddSingleton<IClock>(sp => sp.GetRequiredService<MutableClock>());
    builder.Services.AddSingleton<MockCalendarStore>(sp =>
        new MockCalendarStore(calendarOptions, sp.GetRequiredService<IClock>()));
    builder.Services.AddSingleton<ICalendarStore>(sp => sp.GetRequiredService<MockCalendarStore>());
}
else
{
    builder.Services.AddSingleton<IClock, SystemClock>();
}
if (mode.Equals("Dataverse", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHttpClient<DataverseCalendarStore>();
    builder.Services.AddSingleton<ICalendarStore>(sp => sp.GetRequiredService<DataverseCalendarStore>());
}

if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING")))
{
    builder.Services.AddOpenTelemetry()
        .UseFunctionsWorkerDefaults()
        .UseAzureMonitorExporter();
}

builder.Build().Run();
