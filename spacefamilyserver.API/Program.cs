using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Serilog;
using SpaceFamilyServer.Api.Options;
using SpaceFamilyServer.Api.Services;
using SpaceFamilyServer.Api.Json;
using Polly;
using SpaceFamilyServer.API.Services;
using Google.Cloud.Firestore;

var builder = WebApplication.CreateBuilder(args);

// ---- Logging (Serilog)
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File("logs/api-.log", rollingInterval: RollingInterval.Day)
    .CreateLogger();

builder.Host.UseSerilog();

// Firestore
builder.Services.AddSingleton(provider =>
{
    var projectId = builder.Configuration["Firebase:ProjectId"];
    return FirestoreDb.Create(projectId);
});

// ---- Controllers + JSON options
builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.Converters.Add(new DateOnlyJsonConverter());
    });

// ---- Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// ---- Health checks
builder.Services.AddHealthChecks();

// ---- Upload limits (15 MB)
builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = 15 * 1024 * 1024;
});

// ---- Options
builder.Services.Configure<OpenAiOptions>(builder.Configuration.GetSection(OpenAiOptions.SectionName));
builder.Services.Configure<FlyersScraperOptions>(builder.Configuration.GetSection(FlyersScraperOptions.SectionName));

// ---- App services
builder.Services.AddScoped<IFlyerParserService, FlyerParserService>();
builder.Services.AddScoped<IFlyersScraperService, FlyersScraperService>();

// ---- HttpClient + Microsoft Resilience for OpenAI
builder.Services.AddHttpClient("OpenAI", (sp, client) =>
{
    var opt = sp.GetRequiredService<IOptions<OpenAiOptions>>().Value;

    if (string.IsNullOrWhiteSpace(opt.ApiKey))
        throw new InvalidOperationException("OpenAI:ApiKey is missing. Configure it via User Secrets or environment variables.");

    // Normalize BaseUrl to end with /v1/
    var baseUri = NormalizeOpenAiBaseUri(opt.BaseUrl);
    client.BaseAddress = baseUri;

    // Prefer resilience timeouts over HttpClient.Timeout to avoid conflicting timeout behavior.
    client.Timeout = Timeout.InfiniteTimeSpan;

    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opt.ApiKey);
})
.AddStandardResilienceHandler(options =>
{
    // Vision + structured outputs can be slower than typical REST calls.
    options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(180);
    options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(90);

    options.Retry.MaxRetryAttempts = 3;
    options.Retry.BackoffType = DelayBackoffType.Exponential;
    options.Retry.Delay = TimeSpan.FromMilliseconds(300);
    options.Retry.ShouldHandle = args =>
    {
        if (args.Outcome.Exception is HttpRequestException)
            return ValueTask.FromResult(true);

        if (args.Outcome.Result is HttpResponseMessage r)
        {
            var code = (int)r.StatusCode;
            if (code is 429 or 502 or 503 or 504)
                return ValueTask.FromResult(true);
        }

        return ValueTask.FromResult(false);
    };

    // Circuit breaker: sampling duration must be >= 2x AttemptTimeout.
    options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(180);
    options.CircuitBreaker.FailureRatio = 0.5;
    options.CircuitBreaker.MinimumThroughput = 10;
    options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(15);
});

// ---- HttpClient + Microsoft Resilience for Circulaires.com scraping
builder.Services.AddHttpClient("Flyers", (sp, client) =>
{
    var opt = sp.GetRequiredService<IOptions<FlyersScraperOptions>>().Value;

    client.BaseAddress = new Uri(string.IsNullOrWhiteSpace(opt.BaseUrl)
        ? "https://www.circulaires.com/"
        : opt.BaseUrl.TrimEnd('/') + "/");

    // Prefer resilience timeouts over HttpClient.Timeout to avoid conflicting timeout behavior.
    client.Timeout = Timeout.InfiniteTimeSpan;

    // Some sites behave better with a real UA.
    client.DefaultRequestHeaders.UserAgent.ParseAdd(opt.UserAgent);
    client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
})
.AddStandardResilienceHandler(options =>
{
    options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(60);
    options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(30);

    options.Retry.MaxRetryAttempts = 3;
    options.Retry.BackoffType = DelayBackoffType.Exponential;
    options.Retry.Delay = TimeSpan.FromMilliseconds(250);
    options.Retry.ShouldHandle = args =>
    {
        if (args.Outcome.Exception is HttpRequestException)
            return ValueTask.FromResult(true);

        if (args.Outcome.Result is HttpResponseMessage r)
        {
            var code = (int)r.StatusCode;
            if (code is 429 or 502 or 503 or 504)
                return ValueTask.FromResult(true);
        }

        return ValueTask.FromResult(false);
    };

    options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(90);
    options.CircuitBreaker.FailureRatio = 0.5;
    options.CircuitBreaker.MinimumThroughput = 10;
    options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(10);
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

static Uri NormalizeOpenAiBaseUri(string baseUrl)
{
    if (string.IsNullOrWhiteSpace(baseUrl))
        return new Uri("https://api.openai.com/v1/");

    var trimmed = baseUrl.Trim();

    // Ensure absolute
    if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        throw new InvalidOperationException($"Invalid OpenAI BaseUrl: {baseUrl}");

    var path = uri.AbsolutePath.TrimEnd('/');

    // Accept base like https://api.openai.com, https://api.openai.com/v1, https://api.openai.com/v1/
    if (!path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        path = (path == "" || path == "/") ? "/v1" : path + "/v1";

    var builder = new UriBuilder(uri)
    {
        Path = path + "/"
    };

    return builder.Uri;
}
