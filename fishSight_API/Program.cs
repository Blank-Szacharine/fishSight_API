using System.Threading.RateLimiting;
using fishSight_API.Auth;
using fishSight_API.Controllers;
using fishSight_API.Entities;
using fishSight_API.Repositories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

// `dotnet run -- user ...` manages accounts instead of starting the web server (see Auth/UserAdminCommand.cs).
bool isAdminCommand = args.Length > 0 && args[0] == UserAdminCommand.Verb;

var builder = WebApplication.CreateBuilder(isAdminCommand ? Array.Empty<string>() : args);
if (isAdminCommand)
{
    // Admin commands run outside Development too, so read a developer's user-secrets explicitly.
    // (A server has none and uses environment variables instead.)
    builder.Configuration.AddUserSecrets<Program>(optional: true);
}

// Add services to the container.
builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    // Lets Swagger's "Authorize" button send a bearer token, for trying /api/auth/me.
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Paste the accessToken from POST /api/auth/login.",
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = Array.Empty<string>(),
    });
});

// Database (SQL Server, "finsap" schema). The connection string is a secret: set it with the
// environment variable ConnectionStrings__default on the server, or with
// `dotnet user-secrets set ConnectionStrings:default "<value>"` on a developer machine.
var connectionString = builder.Configuration.GetConnectionString("default");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException(
        "ConnectionStrings:default is not set. Set the ConnectionStrings__default environment variable " +
        "or run `dotnet user-secrets set ConnectionStrings:default \"<value>\"` (see LOGIN.md).");
builder.Services.AddDbContext<FinsapContext>(options =>
    options.UseSqlServer(connectionString));
builder.Services.AddTransient<IFishRepository, FishRepository>();

// Login (optional for app users; the fish endpoints stay open). See Auth/ and Controllers/AuthController.cs.
builder.Services.AddOptions<JwtOptions>()
    .Bind(builder.Configuration.GetSection(JwtOptions.Section))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((options, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;
        options.MapInboundClaims = false; // keep "sub", "email", "name" as issued
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = jwt.GetSecurityKey(),
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            ClockSkew = TimeSpan.FromMinutes(1),
        };
    });
builder.Services.AddAuthorization();

// Slow down password guessing: 5 login attempts per minute per IP address.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(AuthController.LoginRateLimit, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

// Add CORS services
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll",
        builder =>
        {
            builder.AllowAnyOrigin()
                   .AllowAnyMethod()
                   .AllowAnyHeader();
        });
});

var app = builder.Build();

if (isAdminCommand)
{
    using var scope = app.Services.CreateScope();
    return await UserAdminCommand.RunAsync(args[1..], scope.ServiceProvider.GetRequiredService<FinsapContext>());
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
#if !DEBUG
app.UseHttpsRedirection();
#endif
// Use CORS middleware
app.UseCors("AllowAll");

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
return 0;
