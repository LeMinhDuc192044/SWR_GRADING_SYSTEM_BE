using System.Text;
using Application.Common;
using Application.Common.Interfaces;
using Application.Interfaces;
using Application.Services;
using Application.Validators.PaperSets;
using DotNetEnv;
using FluentValidation;
using FluentValidation.AspNetCore;
using Infrastructure.Configurations;
using Infrastructure.Persistence.Repositories;
using Infrastructure.Services;
using Infrastructure.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using WebApi;

var builder = WebApplication.CreateBuilder(args);

var envPath = Path.Combine(
    builder.Environment.ContentRootPath,
    "..",
    "..",
    ".env"
);

Env.Load(Path.GetFullPath(envPath));

// Database
builder.Services.AddDatabase();

// Date driven status updates (daily, also available as POST /api/statuses/sync)
builder.Services.AddHostedService<WebApi.BackgroundServices.StatusUpdateBackgroundService>();

// Background Email Queue + Processor
builder.Services.AddSingleton<Application.Common.Interfaces.IEmailBackgroundQueue, Infrastructure.Services.EmailBackgroundQueue>();
builder.Services.AddHostedService<WebApi.BackgroundServices.EmailBackgroundService>();

// Unit of Work + Repositories
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IAuthService, AuthService>();

var jwtSettings = new JwtSettings
{
    Secret = Environment.GetEnvironmentVariable("JWT_SECRET") ?? string.Empty,
    Issuer = Environment.GetEnvironmentVariable("JWT_ISSUER") ?? string.Empty,
    Audience = Environment.GetEnvironmentVariable("JWT_AUDIENCE") ?? string.Empty,
    ExpirationMinutes = int.TryParse(
        Environment.GetEnvironmentVariable("JWT_EXPIRATION_MINUTES"),
        out var expiration)
        ? expiration
        : 60
};

if (string.IsNullOrWhiteSpace(jwtSettings.Secret) ||
    Encoding.UTF8.GetByteCount(jwtSettings.Secret) < 32)
{
    throw new InvalidOperationException(
        "JWT_SECRET must be configured with at least 32 characters in .env.");
}

if (string.IsNullOrWhiteSpace(jwtSettings.Issuer))
{
    throw new InvalidOperationException(
        "JWT_ISSUER must be configured in .env.");
}

if (string.IsNullOrWhiteSpace(jwtSettings.Audience))
{
    throw new InvalidOperationException(
        "JWT_AUDIENCE must be configured in .env.");
}

// Register JwtSettings so JwtTokenService can receive IOptions<JwtSettings>
builder.Services.Configure<JwtSettings>(options =>
{
    options.Secret = jwtSettings.Secret;
    options.Issuer = jwtSettings.Issuer;
    options.Audience = jwtSettings.Audience;
    options.ExpirationMinutes = jwtSettings.ExpirationMinutes;
});

builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,

            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwtSettings.Secret)),

            ValidateIssuer = true,
            ValidIssuer = jwtSettings.Issuer,

            ValidateAudience = true,
            ValidAudience = jwtSettings.Audience,

            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero
        };
        options.Events = new JwtBearerEvents
        {
            OnChallenge = async context =>
            {
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(ApiResponse.Failure(401, "Unauthorized."));
            },
            OnForbidden = async context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(ApiResponse.Failure(403, "Forbidden."));
            }
        };
    });

builder.Services.AddScoped<ISemesterService, SemesterService>();
builder.Services.AddScoped<ISemesterRepository, SemesterRepository>();
builder.Services.AddScoped<IExaminationService, ExaminationService>();
builder.Services.AddScoped<IGivenFileService, GivenFileService>();
builder.Services.AddScoped<IFailingRubricExcelParser, FailingRubricExcelParser>();
builder.Services.AddScoped<IFailingRubricService, FailingRubricService>();
builder.Services.AddScoped<IExaminationSessionService, ExaminationSessionService>();
builder.Services.AddScoped<IStatusSyncService, StatusSyncService>();
builder.Services.AddScoped<IGradingSessionService, GradingSessionService>();
builder.Services.AddScoped<IExaminationRepository, ExaminationRepository>();
builder.Services.AddScoped<IPaperSetService, PaperSetService>();
builder.Services.AddScoped<IPaperSetRepository, PaperSetRepository>();
builder.Services.AddScoped<ISubmissionRepository, SubmissionRepository>();
builder.Services.AddScoped<ISubmissionService, SubmissionService>();
builder.Services.AddScoped<ISubmissionParsedAnswerService, SubmissionParsedAnswerService>();
builder.Services.AddScoped<ISubmissionGradingService, SubmissionGradingService>();
builder.Services.AddScoped<IApplicationService, ApplicationService>();
builder.Services.AddScoped<IReportService, ReportService>();
builder.Services.AddScoped<IStudentCodeExcelReader, StudentCodeExcelReader>();
builder.Services.AddScoped<IAiModelService, AiModelService>();
// Smtp Settings
builder.Services.Configure<SmtpSettings>(options =>
{
    options.Host = Environment.GetEnvironmentVariable("SMTP_HOST") ?? string.Empty;
    options.Port = int.TryParse(Environment.GetEnvironmentVariable("SMTP_PORT"), out var port) ? port : 587;
    options.SenderEmail = Environment.GetEnvironmentVariable("SMTP_SENDER_EMAIL") ?? string.Empty;
    options.SenderName = Environment.GetEnvironmentVariable("SMTP_SENDER_NAME") ?? "SWR Grading System";
    options.Password = Environment.GetEnvironmentVariable("SMTP_PASSWORD") ?? string.Empty;
    options.EnableSsl = !bool.TryParse(Environment.GetEnvironmentVariable("SMTP_ENABLE_SSL"), out var enableSsl) || enableSsl;
});
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.AddScoped<IStudentService, StudentService>();
builder.Services.AddScoped<IMonitorService, MonitorService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IDiagramRepository, DiagramRepository>();
builder.Services.AddScoped<IDiagramElementRepository, DiagramElementRepository>();
builder.Services.AddScoped<IAssignmentService, AssignmentService>();
builder.Services.AddScoped<IDiagramService, DiagramService>();
    builder.Services.AddScoped<ISubmissionDiagramService, SubmissionDiagramService>();
builder.Services.AddScoped<IDiagramElementService, DiagramElementService>();
builder.Services.AddHttpClient<SupabaseStorage>();
builder.Services.AddHttpClient<IGeminiAIService, GeminiAIService>(client =>
{
    client.Timeout = TimeSpan.FromMinutes(5);
});
builder.Services.AddHttpClient<IAiModelKeyValidator, GeminiApiKeyValidator>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddScoped<ISupabaseStorage>(sp =>
{
    var inner = sp.GetRequiredService<SupabaseStorage>();
    return new EncryptedSupabaseStorage(inner);
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IImageUrlProvider, WebApi.Common.ParsedAnswerImageUrlProvider>();

// Controllers
builder.Services.AddControllers();
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var message = string.Join(" ", context.ModelState.Values
            .SelectMany(value => value.Errors)
            .Select(error => error.ErrorMessage)
            .Where(message => !string.IsNullOrWhiteSpace(message)));

        return new BadRequestObjectResult(
            ApiResponse.Failure(400, string.IsNullOrWhiteSpace(message) ? "Dữ liệu không hợp lệ." : message));
    };
});

builder.Services.AddFluentValidationAutoValidation();
builder.Services.AddFluentValidationClientsideAdapters();
builder.Services.AddValidatorsFromAssemblyContaining<CreatePaperSetRequestValidator>();

// CORS
var corsOrigins = (Environment.GetEnvironmentVariable("CORS_ALLOWED_ORIGINS") ??
    "http://localhost:5173,https://swr-grading-git-dev-huynguyens-projects-3b39a813.vercel.app,https://swr-grading-ochre.vercel.app")
    .Split(
        ',',
        StringSplitOptions.RemoveEmptyEntries |
        StringSplitOptions.TrimEntries);

builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (corsOrigins.Length > 0)
    {
        p.WithOrigins(corsOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    }
    else
    {
        p.AllowAnyOrigin()
            .AllowAnyHeader()
            .AllowAnyMethod();
    }
}));

// Swagger
builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc(
        "v1",
        new OpenApiInfo
        {
            Title = "Backend.Server1",
            Version = "v1"
        });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

// A fresh database gets the default selectable AI models; the API key is stored in the
// database so the grading pipeline only reads AiModel rows afterwards.
using (var scope = app.Services.CreateScope())
{
    try
    {
        var aiModelService = scope.ServiceProvider.GetRequiredService<IAiModelService>();
        await aiModelService.EnsureDefaultModelsAsync(Environment.GetEnvironmentVariable("GEMINI_API_KEY"));
    }
    catch (Exception exception)
    {
        app.Logger.LogWarning(exception, "Không thể khởi tạo danh sách AI model mặc định.");
    }
}

app.UseMiddleware<WebApi.Common.GlobalExceptionMiddleware>();

app.UseSwagger();
app.UseSwaggerUI();

app.UseCors();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.MapGet("/health", () => Results.Ok(ApiResponse.Success(new
{
    status = "healthy",
    server = "Backend.Server1",
    time = Application.Common.VietnamTime.Now
})));

app.Run();