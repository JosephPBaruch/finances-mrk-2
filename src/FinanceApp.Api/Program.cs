using System.Reflection;
using FinanceApp.Api.Configuration;
using FinanceApp.Api.Data;
using FinanceApp.Api.Middleware;
using FinanceApp.Api.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;

// This project uses C# "top-level statements." Because it is a Web SDK project,
// the compiler turns the statements in this file into the application's generated
// Program.Main entry point. Nothing has to call Program.cs explicitly.
//
// CreateBuilder prepares the web host and combines configuration from sources such
// as appsettings.json, environment variables, command-line arguments, and (during
// local development) user secrets. It also creates the dependency-injection service
// collection exposed by builder.Services.
var builder = WebApplication.CreateBuilder(args);

// Keep application data protection separate from the process-local authentication keys.
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"]
    ?? throw new InvalidOperationException("DataProtection:KeysPath is required.");
var dataProtectionKeysDirectory = new DirectoryInfo(Path.GetFullPath(dataProtectionKeysPath));
Directory.CreateDirectory(dataProtectionKeysDirectory.FullName);
builder.Services.AddDataProtection()
    .SetApplicationName("FinanceApp")
    .PersistKeysToFileSystem(dataProtectionKeysDirectory);

// builder.Services is a list of instructions for creating application dependencies.
// Calling Build() later turns these registrations into the service provider that
// supplies constructor arguments to controllers and services automatically.
builder.Services.AddProblemDetails();
builder.Services.AddHttpContextAccessor();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

    // The API is reachable only through the private Compose network, whose subnet can
    // change whenever the project is recreated. Trust its gateway rather than pinning a
    // transient container address; the API itself is never attached to the public proxy network.
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "financeapp.admin";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromMinutes(10);
        options.DataProtectionProvider = new EphemeralDataProtectionProvider();
        options.Events.OnCheckSlidingExpiration = context =>
        {
            if (context.Request.Path == "/api/auth/activity") context.ShouldRenew = true;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return context.Response.WriteAsJsonAsync(new
            {
                status = 401,
                title = "Authentication required",
                detail = "Sign in with the admin account to access this resource."
            });
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return context.Response.WriteAsJsonAsync(new
            {
                status = 403,
                title = "Access denied",
                detail = "The current session cannot access this resource."
            });
        };
    });
builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder()
    .RequireAuthenticatedUser()
    .Build());
builder.Services.AddControllers().ConfigureApiBehaviorOptions(options =>
{
    options.InvalidModelStateResponseFactory = ApiValidationProblemDetailsFactory.Create;
});

// Bind the "Plaid" and "Encryption" configuration sections to typed options classes.
// IOptions<PlaidOptions> can then be constructor-injected wherever it is needed.
builder.Services.AddOptions<PlaidOptions>()
    .Bind(builder.Configuration.GetSection(PlaidOptions.SectionName))
    .ValidateDataAnnotations();
builder.Services.Configure<EncryptionOptions>(builder.Configuration.GetSection(EncryptionOptions.SectionName));

var connectionString = builder.Configuration.GetConnectionString("FinanceDatabase")
    ?? throw new InvalidOperationException("ConnectionStrings:FinanceDatabase is required.");

// AddDbContext registers one FinanceDbContext per dependency-injection scope. For
// normal web traffic, a scope lasts for one HTTP request.
builder.Services.AddDbContext<FinanceDbContext>(options => options.UseSqlite(connectionString));

// Register a typed HttpClient. When a class asks for IPlaidService, the container
// creates PlaidService with an HttpClient configured here. IHttpClientFactory pools
// the underlying network handlers so the app does not manage sockets manually.
builder.Services.AddHttpClient<IPlaidService, PlaidService>((services, client) =>
{
    var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PlaidOptions>>().Value;
    client.BaseAddress = options.BaseUri;
    client.Timeout = TimeSpan.FromSeconds(60);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("FinanceApp/1.0");
});

// These are scoped registrations, not singletons. Each HTTP request receives one
// instance of each service, and services resolved during that request can safely
// share its scoped FinanceDbContext.
builder.Services.AddScoped<IEncryptionService, AesGcmEncryptionService>();
builder.Services.AddSingleton<IPasswordHashingService, Pbkdf2PasswordHashingService>();
builder.Services.AddScoped<ICurrentUserService, AuthenticatedCurrentUserService>();
builder.Services.AddScoped<IBankConnectionService, BankConnectionService>();
builder.Services.AddScoped<ITransactionSyncService, TransactionSyncService>();
builder.Services.AddHostedService<TransactionSyncWorker>();

// Register services that generate the OpenAPI document and Swagger UI.
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Finance App API",
        Version = "v1",
        Description = "Phase 1 personal-finance backend with Plaid Sandbox integration."
    });
    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath)) options.IncludeXmlComments(xmlPath);
});

// Build finalizes the dependency-injection container and creates the application.
var app = builder.Build();

// Everything below configures the HTTP request pipeline. Requests pass through the
// exception middleware first, then are routed to the matching controller action.
// Restore the original client address and HTTPS scheme supplied by Nginx Proxy Manager
// before authentication decides whether its cookie needs the Secure attribute.
app.UseForwardedHeaders();
app.UseMiddleware<ExceptionHandlingMiddleware>();
// Turn framework-generated empty error responses (for example, unknown routes or methods)
// into the same RFC 7807 Problem Details format used by controllers and exception handling.
app.UseStatusCodePages();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Finance App API v1");
        options.RoutePrefix = "swagger";
    });
}

app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// Startup code is not running inside an HTTP request, so create a temporary scope
// before resolving the scoped FinanceDbContext. Apply pending EF Core migrations
// before the server begins accepting requests.
await using (var scope = app.Services.CreateAsyncScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<FinanceDbContext>();
    var dataSource = dbContext.Database.GetDbConnection().DataSource;
    var databaseDirectory = Path.GetDirectoryName(Path.GetFullPath(dataSource));
    if (!string.IsNullOrEmpty(databaseDirectory)) Directory.CreateDirectory(databaseDirectory);
    await dbContext.Database.MigrateAsync();
}

// Start the web server and keep the process alive until it is shut down.
await app.RunAsync();

// Top-level statements generate a Program class automatically. Declaring another
// partial piece makes that generated class accessible to integration-test tooling.
public partial class Program;
