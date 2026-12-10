using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.EntityFrameworkCore;
using QualityAssurance.Api.Auth;
using QualityAssurance.Api.Data;
using QualityAssurance.Api.Dtos;
using QualityAssurance.Api.Endpoints;
using QualityAssurance.Api.Services;
using SonAero.Platform.Diagnostics;
using SonAero.Platform.Features;
using SonAero.Platform.Integrations;
using SonAero.Platform.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddScoped<QualityAssuranceUserService>();
builder.Services.AddScoped<IQualityAssuranceAccessStore, QualityAssuranceAccessStore>();
builder.Services.AddScoped<QualityAssuranceAccessPreviewService>();
builder.Services.AddScoped<QualityAssignmentService>();
builder.Services.AddScoped<QualityTeamService>();
builder.Services.AddScoped<QualityOperationalTeamInitializer>();
builder.Services.AddScoped<QualityWorkflowService>();
builder.Services.AddScoped<QualityLegacyAssignmentReconciler>();
builder.Services.AddScoped<QualityShipmentService>();
builder.Services.AddScoped<QualityShipmentCommentService>();
builder.Services.AddOptions<PortalPushOptions>()
    .Bind(builder.Configuration.GetSection(PortalPushOptions.SectionName));
builder.Services.AddHttpClient<IArdaPushNotificationPublisher, PortalPushNotificationPublisher>(client =>
    client.Timeout = TimeSpan.FromSeconds(5))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        // IIS can require Windows authentication before the producer-key endpoint is reached.
        UseDefaultCredentials = OperatingSystem.IsWindows() && !builder.Environment.IsDevelopment(),
        AllowAutoRedirect = false,
        UseCookies = false,
    });
builder.Services.AddSingleton<QualityMentionDeliverySignal>();
builder.Services.AddSingleton<IQualityMentionDeliverySignal>(services => services.GetRequiredService<QualityMentionDeliverySignal>());
builder.Services.AddHostedService<QualityPortalPushBridgeWorker>();
builder.Services.AddScoped<QualityShipmentImportService>();
builder.Services.AddScoped<QualityShipmentGridExportService>();
builder.Services.AddScoped<QualityShippingLayoutService>();
builder.Services.AddScoped<QualityPermissionSeeder>();
builder.Services.Configure<QualityIntegrationOptions>(
    builder.Configuration.GetSection(QualityIntegrationOptions.SectionName));
builder.Services.AddSingleton<IIntegrationSecretProtector, MachineIntegrationSecretProtector>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IQualityIntegrationCredentialReader, QualityIntegrationCredentialReader>();
builder.Services.AddScoped<IEnterpriseProviderSource, QualityEnterpriseProviderSource>();
builder.Services.AddUniversalFulcrumSync(builder.Configuration,
    services => services.GetRequiredService<QualityAssuranceAccessDbContext>().Database.GetDbConnection());
builder.Services.AddHttpClient<FulcrumQualityShipmentProvider>(client =>
{
    client.Timeout = TimeSpan.FromMinutes(5);
}).UseSharedFulcrumSnapshots();
builder.Services.AddScoped<IQualityShipmentProvider>(serviceProvider =>
    serviceProvider.GetRequiredService<FulcrumQualityShipmentProvider>());
builder.Services.AddScoped<IQualityShipmentProvider, AcumaticaQualityShipmentProvider>();
builder.Services.AddScoped<IQualityShipmentSyncService, QualityShipmentSyncService>();
builder.Services.AddHostedService<QualityShipmentSyncWorker>();
builder.Services.AddDbContext<QualityAssuranceAccessDbContext>((serviceProvider, options) =>
{
    var configuration = serviceProvider.GetRequiredService<IConfiguration>();
    var provider = configuration["Database:Provider"] ?? "SqlServer";
    var connectionString = configuration.GetConnectionString("ModuleAccessStore")
        ?? throw new InvalidOperationException("ConnectionStrings:ModuleAccessStore is required.");
    if (string.Equals(provider, "Sqlite", StringComparison.OrdinalIgnoreCase))
        options.UseSqlite(connectionString);
    else
        options.UseSqlServer(connectionString);
});
builder.Services.AddArdaErrorTracking<QualityAssuranceAccessDbContext>("quality-assurance", "Quality Assurance");
builder.Services.AddDbContext<QualityAssuranceDbContext>((serviceProvider, options) =>
{
    var configuration = serviceProvider.GetRequiredService<IConfiguration>();
    var provider = configuration["QualityDatabase:Provider"]
        ?? configuration["Database:Provider"]
        ?? "SqlServer";
    var connectionString = configuration.GetConnectionString("QualityStore")
        ?? throw new InvalidOperationException("ConnectionStrings:QualityStore is required.");
    if (string.Equals(provider, "Sqlite", StringComparison.OrdinalIgnoreCase))
        options.UseSqlite(connectionString);
    else
        options.UseSqlServer(connectionString);
});
builder.Services.AddCors(options => options.AddPolicy("HubAdmin", policy =>
{
    var origins = new[]
    {
        builder.Configuration["Portal:Url"],
        "http://localhost:5140",
        "http://127.0.0.1:5140",
        "https://hub.son4l.local",
        "https://SON-IIS2:6140"
    }.Where(origin => !string.IsNullOrWhiteSpace(origin)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    policy.WithOrigins(origins!).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
}));
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
});

var authMode = builder.Configuration["Authentication:Mode"]
    ?? (builder.Environment.IsDevelopment() ? "Development" : "Windows");
if (string.Equals(authMode, "Windows", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
}
else if (string.Equals(authMode, "Development", StringComparison.OrdinalIgnoreCase)
    && builder.Environment.IsDevelopment())
{
    builder.Services.AddAuthentication(DevelopmentAuthenticationHandler.SchemeName)
        .AddScheme<AuthenticationSchemeOptions, DevelopmentAuthenticationHandler>(
            DevelopmentAuthenticationHandler.SchemeName,
            _ => { });
}
else
{
    throw new InvalidOperationException(
        $"Authentication mode '{authMode}' is invalid for environment '{builder.Environment.EnvironmentName}'.");
}

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(QualityAssurancePolicies.ModuleView, policy => policy.RequireClaim(
        QualityAssurancePolicies.PermissionClaim,
        QualityAssurancePermissions.ModuleView));
    foreach (var permission in QualityAssurancePermissions.All)
    {
        options.AddPolicy(permission.Key, policy => policy.RequireClaim(
            QualityAssurancePolicies.PermissionClaim,
            permission.Key));
    }
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<QualityPermissionSeeder>()
        .SeedAsync(CancellationToken.None);
    var db = scope.ServiceProvider.GetRequiredService<QualityAssuranceDbContext>();
    await db.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<QualityOperationalTeamInitializer>()
        .InitializeAsync(CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<QualityLegacyAssignmentReconciler>()
        .ReconcileAsync(CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<ArdaErrorSchemaInitializer<QualityAssuranceAccessDbContext>>()
        .InitializeAsync(CancellationToken.None);
}

app.UseArdaErrorTracking();
app.UseRouting();
app.UseCors("HubAdmin");
app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/health"))
    {
        await next();
        return;
    }

    if (context.User.Identity?.IsAuthenticated != true)
    {
        await context.ChallengeAsync();
        return;
    }

    var previews = context.RequestServices.GetRequiredService<QualityAssuranceAccessPreviewService>();
    var previewEndpoint = context.Request.Path.StartsWithSegments("/access-preview/start")
        || context.Request.Path.StartsWithSegments("/access-preview/end");
    if (previewEndpoint)
    {
        await next();
        return;
    }

    var normalLaunch = context.Request.Query.ContainsKey("launch");
    if (normalLaunch)
        await previews.RevokeAndClearAsync(context, context.RequestAborted);

    if (!normalLaunch && context.Request.Cookies.ContainsKey(QualityAssuranceAccessPreviewService.CookieName))
    {
        var previewAccess = await previews.ResolveActiveAsync(context, context.RequestAborted);
        if (previewAccess is null)
        {
            previews.DeleteCookie(context);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new ErrorDto(
                "InvalidAccessPreview",
                "This access preview is invalid, expired, or no longer authorized. Return to the Hub and start a new preview."));
            return;
        }

        context.Items[QualityAssurancePolicies.AccessItem] = previewAccess;
        context.User = QualityAssurancePolicies.Attach(context.User, previewAccess);
        if (!AccessPreviewRequests.IsReadOnlyMethod(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new ErrorDto(
                "PreviewReadOnly",
                "Access preview is read-only. Return to Admin to make changes."));
            return;
        }

        await next();
        return;
    }

    var users = context.RequestServices.GetRequiredService<QualityAssuranceUserService>();
    var access = await users.ResolveAccessAsync(context.User, context.RequestAborted);
    if (access is null)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new ErrorDto(
            "QualityAssuranceAccessDenied",
            "Your active SON-AERO account does not have permission to access Quality Assurance."));
        return;
    }

    context.Items[QualityAssurancePolicies.AccessItem] = access;
    context.User = QualityAssurancePolicies.Attach(context.User, access);
    await next();
});
app.UseAuthorization();
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (UnauthorizedAccessException exception) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new ErrorDto("Forbidden", exception.Message));
    }
    catch (ArgumentException exception) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new ErrorDto("ValidationError", exception.Message));
    }
    catch (QualityWorkflowConfigurationException exception) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new ErrorDto("WorkflowConfigurationError", exception.Message));
    }
    catch (DbUpdateConcurrencyException) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new ErrorDto(
            "ConcurrencyConflict",
            "This record changed after you opened it. Refresh and try again."));
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapPost("/access-preview/start", async (
    HttpContext context,
    QualityAssuranceAccessPreviewService previews,
    CancellationToken cancellationToken) =>
{
    if (!context.Request.HasFormContentType)
        return Results.BadRequest(new ErrorDto("InvalidAccessPreview", "A preview token is required."));
    var form = await context.Request.ReadFormAsync(cancellationToken);
    var result = await previews.StartAsync(context, form["token"].ToString(), cancellationToken);
    return result.Succeeded
        ? Results.Redirect("/")
        : Results.Json(new ErrorDto(result.ErrorCode!, result.ErrorMessage!), statusCode: StatusCodes.Status403Forbidden);
}).DisableAntiforgery().RequireAuthorization();

app.MapGet("/access-preview/end", async (
    HttpContext context,
    QualityAssuranceAccessPreviewService previews,
    CancellationToken cancellationToken) =>
{
    await previews.RevokeAndClearAsync(context, cancellationToken);
    return Results.Redirect(previews.GetReturnToAdminUrl(context));
}).RequireAuthorization();

var api = app.MapGroup("/api");
api.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
api.MapGet("/me", async (HttpContext context, QualityWorkflowService workflows, CancellationToken cancellationToken) =>
{
    var access = context.Items[QualityAssurancePolicies.AccessItem]
        as QualityAssuranceAccessProfile;
    return access is null
        ? Results.Forbid()
        : Results.Ok(QualityAssuranceUserService.Current(access) with
        {
            WorkflowRestrictedActions = await workflows.GetRestrictedActionsAsync(access, cancellationToken)
        });
}).RequireAuthorization(QualityAssurancePolicies.ModuleView);
api.MapGet("/benny/idle-settings", async (
    QualityAssuranceAccessDbContext db,
    CancellationToken cancellationToken) => Results.Ok(await BennyIdleSettingsStore.ReadAsync(
        db.Database.GetDbConnection(),
        BennyIdleModules.QualityAssurance,
        cancellationToken)))
    .RequireAuthorization(QualityAssurancePolicies.ModuleView);
api.RequireAuthorization(QualityAssurancePolicies.ModuleView)
    .MapQualityShippingEndpoints()
    .MapQualityWorkflowEndpoints()
    .MapQualityTeamEndpoints()
    .MapQualityCommentEndpoints();

app.MapFallback("/api/{**path}", async context =>
{
    context.Response.StatusCode = StatusCodes.Status404NotFound;
    await context.Response.WriteAsJsonAsync(new ErrorDto(
        "NotFound",
        "The requested API endpoint does not exist."));
});
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
