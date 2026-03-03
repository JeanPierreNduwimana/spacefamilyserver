using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Http.Resilience;
using Serilog;

using SpaceFamilyServer.Api.Options;
using SpaceFamilyServer.Api.Services;
using SpaceFamilyServer.Api.Json;
using Polly;
var builder = WebApplication.CreateBuilder(args);

// ---- Logging (Serilog)
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File("logs/api-.log", rollingInterval: RollingInterval.Day)
    .CreateLogger();

builder.Host.UseSerilog();

// ---- Controllers + Swagger
builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.Converters.Add(new DateOnlyJsonConverter());
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();


// Flyer parsing service
builder.Services.AddScoped<IFlyerParserService, OpenAiFlyerParserService>();
// ---- Health checks
builder.Services.AddHealthChecks();


// OpenAI options
builder.Services.Configure<OpenAiOptions>(builder.Configuration.GetSection(OpenAiOptions.SectionName));
// ---- Upload limits (15MB default; you can bind from config later)
builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = 15 * 1024 * 1024;
});

// ---- Options (OpenAI)
builder.Services.Configure<OpenAIOptions>(builder.Configuration.GetSection(OpenAIOptions.SectionName));

// ---- HttpClient + Microsoft Resilience (instead of Polly.Extensions.Http)
builder.Services.AddHttpClient("OpenAI", (sp, client) =>
{
    var opt = sp.GetRequiredService<IOptions<OpenAIOptions>>().Value;

    client.BaseAddress = new Uri(opt.BaseUrl);

    // Prefer resilience timeouts over HttpClient.Timeout to avoid conflicting timeout behavior.
    client.Timeout = Timeout.InfiniteTimeSpan;

    if (string.IsNullOrWhiteSpace(opt.ApiKey))
        throw new InvalidOperationException("OpenAI:ApiKey is missing. Use User Secrets or environment variable.");

    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opt.ApiKey);
})
.AddStandardResilienceHandler(options =>
{
    // Total time allowed for the entire request including retries
    options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(60);

    // Per-attempt timeout (each try)
    options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(30);

    // Retry policy (transient faults)
    options.Retry.MaxRetryAttempts = 3;
    options.Retry.BackoffType = DelayBackoffType.Exponential;
    options.Retry.Delay = TimeSpan.FromMilliseconds(200);

    // Circuit breaker (avoid hammering a failing dependency)
    options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(60);
    options.CircuitBreaker.FailureRatio = 0.5;
    options.CircuitBreaker.MinimumThroughput = 10;
    options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(15);
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapHealthChecks("/health");
app.MapControllers();

app.Run();

public sealed class OpenAIOptions
{
    public const string SectionName = "OpenAI";

    public string ApiKey { get; init; } = "";
    public string Model { get; init; } = "gpt-4.1-mini";
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";

    // Kept for compatibility with your appsettings; actual timeouts are configured in the resilience handler.
    public int RequestTimeoutSeconds { get; init; } = 60;
}
