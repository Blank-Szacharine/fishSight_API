using System.Threading.RateLimiting;
using fishSight_API.Auth;
using fishSight_API.Controllers;
using fishSight_API.Entities;
using fishSight_API.Repositories;
using fishSight_API.Submissions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

// `dotnet run -- user ...` and `dotnet run -- drive ...` are admin commands: they run and exit
// instead of starting the web server (see Auth/UserAdminCommand.cs, Submissions/DriveAdminCommand.cs).
bool isAdminCommand = args.Length > 0 && args[0] is UserAdminCommand.Verb or DriveAdminCommand.Verb;

var builder = WebApplication.CreateBuilder(isAdminCommand ? Array.Empty<string>() : args);
if (isAdminCommand)
{
    // Admin commands run outside Development too, so read a developer's user-secrets explicitly.
    // (A server has none and uses environment variables instead.)
    builder.Configuration.AddUserSecrets<Program>(optional: true);
    // Keep command output readable: no SQL or startup logging (commands print their own errors).
    builder.Logging.ClearProviders();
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

// Photo submissions from signed-in app users, uploaded to Google Drive in the background.
// See SUBMISSIONS.md and Controllers/SubmissionsController.cs.
builder.Services.AddOptions<SubmissionOptions>()
    .Bind(builder.Configuration.GetSection(SubmissionOptions.Section))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.Configure<GoogleDriveOptions>(builder.Configuration.GetSection(GoogleDriveOptions.Section));
builder.Services.AddSingleton<IDriveStorage>(services =>
{
    var drive = services.GetRequiredService<IOptions<GoogleDriveOptions>>().Value;
    if (drive.HasGoogleCredentials) return ActivatorUtilities.CreateInstance<GoogleDriveStorage>(services);
    if (!string.IsNullOrWhiteSpace(drive.LocalMirrorPath)) return ActivatorUtilities.CreateInstance<LocalFolderDriveStorage>(services);
    return new UnconfiguredDriveStorage();
});
builder.Services.AddSingleton<UploadSignal>();
builder.Services.AddSingleton<DriveUploadWorker>();
builder.Services.AddHostedService(services => services.GetRequiredService<DriveUploadWorker>());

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
    return args[0] == UserAdminCommand.Verb
        ? await UserAdminCommand.RunAsync(args[1..], scope.ServiceProvider.GetRequiredService<FinsapContext>())
        : await DriveAdminCommand.RunAsync(args[1..], scope.ServiceProvider);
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

// Admin review page (wwwroot/admin), served at /admin/. Its data comes from /api/admin, which
// only admin accounts can use; the page itself is static.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/admin"))
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy =
            "default-src 'self'; img-src 'self' blob:; script-src 'self'; style-src 'self'; connect-src 'self'; " +
            "frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers.CacheControl = "no-cache";
    }
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
return 0;
