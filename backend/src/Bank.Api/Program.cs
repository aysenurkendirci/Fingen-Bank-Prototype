using System.Text;
using System.Text.Json;
using Bank.Api.ErrorHandling;
using Bank.Api.Logging;
using Bank.Api.Security;
using Bank.Api.Security.RateLimiting;
using Bank.Api.Serialization;
using Bank.Application;
using Bank.Application.Abstractions.Repositories;
using Bank.Application.Abstractions.Security;
using Bank.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Serilog;
using Serilog.Formatting.Compact;

var builder = WebApplication.CreateBuilder(args);

// Every JSON body here is small. The statement import raises its own limit for the file it accepts.
// No Server header either: which web server answers is nothing a client needs to know (ASVS 14.3.3).
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Limits.MaxRequestBodySize = 1024 * 1024;
    kestrel.AddServerHeader = false;
});

// Structured logs: in production every line is one JSON object (with CorrelationId, UserId and so on as fields)
// that a log store can index; in development they stay readable in the console.
builder.Host.UseSerilog((context, services, logger) =>
{
    logger.ReadFrom.Configuration(context.Configuration)
          .ReadFrom.Services(services)
          .Enrich.FromLogContext();

    if (context.HostingEnvironment.IsDevelopment())
        logger.WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}");
    else
        logger.WriteTo.Console(new CompactJsonFormatter());
});

builder.Services
    .AddApplication()
    .AddInfrastructure(builder.Configuration);

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.Converters.Add(new UtcDateTimeConverter());

        // Malformed JSON otherwise echoes internal type names and byte offsets back to the caller.
        options.AllowInputFormatterExceptionMessages = false;
    });

// Error responses follow RFC 9457 (application/problem+json)
// Error responses carry the correlation id, so a user can quote it to support.
builder.Services.AddProblemDetails(options =>
    options.CustomizeProblemDetails = context =>
        context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.TraceIdentifier);
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services.AddSharedRateLimitStore(builder.Configuration);
builder.Services.AddAuthRateLimiting(builder.Configuration);
builder.Services.AddMoneyRateLimiting(builder.Configuration);
builder.Services.AddBulkRateLimiting(builder.Configuration);
builder.Services.AddGlobalRateLimiting(builder.Configuration);
builder.Services.Configure<Bank.Application.Common.BankingRules>(builder.Configuration.GetSection(Bank.Application.Common.BankingRules.Section));

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();

// The web app reaches the API on its own origin (nginx, or the dev server's proxy), so no other origin needs
// access. An origin is allowed only when configured, e.g. for running the app from a separate dev host.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAngular", policy =>
    {
        policy.WithOrigins(allowedOrigins)
              .WithMethods("GET", "POST", "PUT", "DELETE")
              .WithHeaders("Authorization", "Content-Type", "Idempotency-Key", "X-Requested-By", "X-Correlation-Id");
    });
});

var jwtKey = builder.Configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is missing");
// HS256 needs a key at least as long as its output; a short one can be brute-forced offline from any token.
if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
    throw new InvalidOperationException("Jwt:Key must be at least 32 bytes long.");
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? throw new InvalidOperationException("Jwt:Issuer is missing");
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? throw new InvalidOperationException("Jwt:Audience is missing");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // A token outlives the account it was issued for, so an erased user's token is refused here.
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var userId = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                var erasure = context.HttpContext.RequestServices.GetRequiredService<IErasureRepository>();

                try
                {
                    if (long.TryParse(userId, out var id) && await erasure.IsErasedAsync(id, context.HttpContext.RequestAborted))
                        context.Fail("The account has been erased.");
                }
                catch (Exception) when (context.HttpContext.RequestAborted.IsCancellationRequested)
                {
                    // The client went away during the check; SQL Server may report that as an error of its own.
                    // Nobody is waiting for an answer, and the request is refused either way.
                    context.Fail("The request was abandoned.");
                }
            }
        };

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            // New tokens are signed with Jwt:Key. To rotate it, move the old key to Jwt:PreviousKeys and set a new one:
            // tokens signed before the change keep working until they expire (minutes), nobody is signed out.
            IssuerSigningKeys = new[] { jwtKey }
                .Concat(builder.Configuration.GetSection("Jwt:PreviousKeys").Get<string[]>() ?? [])
                .Where(key => Encoding.UTF8.GetByteCount(key) >= 32)
                .Select(key => new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)))
                .ToArray(),
            // Only the algorithm the tokens are signed with; anything else (including "none") is refused.
            // Known limit: one shared HMAC key suits a single service that both signs and checks tokens. Other
            // services checking them would need an asymmetric key (RS256/ES256).
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.Zero
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "FinGen API", Version = "v1" });

    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Login yanıtındaki token'ı yapıştırın."
    });

    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

// The API must not serve a schema it was not written for. In development it brings the database up to date
// itself; anywhere else the migrator runs first (see docker-compose.yml), so pending scripts mean a broken
// deployment, and the API stops with the names of the missing scripts instead of failing on the first query.
// A database that cannot be reached is a different matter: the API starts and its readiness check reports it.
{
    var connectionString = builder.Configuration.GetConnectionString("BankDb")!;
    IReadOnlyList<string> pending;
    try
    {
        if (app.Environment.IsDevelopment())
        {
            var result = Bank.Database.DatabaseMigrator.Migrate(connectionString, logToConsole: false);
            if (!result.Successful)
                throw new InvalidOperationException("Database migration failed.", result.Error);
        }

        pending = Bank.Database.DatabaseMigrator.PendingScripts(connectionString);
    }
    catch (System.Data.Common.DbException e)
    {
        app.Logger.LogWarning(e, "Could not check the database schema at startup; readiness will report the database");
        pending = [];
    }

    if (pending.Count > 0)
        throw new InvalidOperationException(
            $"The database is behind this build; run the migrator first. Pending: {string.Join(", ", pending)}");
}

// Behind the nginx container every request arrives from the proxy's address, which would make the per-IP rate
// limit count all users as one. With ReverseProxy:Enabled the client address is taken from X-Forwarded-For.
// Only turn it on where the API is reachable solely through the proxy, or callers could forge the header.
if (app.Configuration.GetValue<bool>("ReverseProxy:Enabled"))
{
    var forwarded = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        ForwardLimit = 1
    };
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
    app.UseForwardedHeaders(forwarded);
}

// The correlation id comes first so every later log line, including errors, carries it.
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();

// Registered before the rest so it also catches exceptions thrown by later middleware.
// The middleware would log every exception as an error with its stack trace, including a wrong password or a
// refused transfer, which are answers rather than faults. GlobalExceptionHandler logs the unexpected ones itself,
// with the request; a client that went away is not logged as an error at all.
app.UseExceptionHandler(new ExceptionHandlerOptions { SuppressDiagnosticsCallback = _ => true });
app.UseMiddleware<SecurityHeadersMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "FinGen API v1"));
}

// Order matters: CORS must answer preflight requests before authentication rejects them.
app.UseCors("AllowAngular");
app.UseAuthentication();
// After authentication, so per-customer limits can see who is asking.
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();

// Liveness answers "is the process up?" without touching dependencies, so a database outage does not get the
// container restarted; readiness answers "can it serve traffic?" and includes the database.
app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = check => check.Tags.Contains("ready") });

app.Run();
