using System.Security.Claims;
using Azure.Core;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using SovereignTrust.Conductor.Hosting;

namespace SovereignTrust.Conductor.ServiceHost;

public interface IApplicationAccess
{
    bool IsConfigured { get; }
    ValueTask<bool> AuthorizeAsync(ClaimsPrincipal caller, AppRequest request, CancellationToken cancellationToken);
}

public sealed class UnavailableApplicationAccess : IApplicationAccess
{
    public bool IsConfigured => false;
    public ValueTask<bool> AuthorizeAsync(ClaimsPrincipal caller, AppRequest request,
        CancellationToken cancellationToken) => ValueTask.FromResult(false);
}

public sealed record ConfiguredRunRequest(string? Plan = null);
public sealed record CallerRunRequest(string AppPath, string? Agent = null, string? Role = null,
    string? Plan = null, string? ContentRoot = null);

public sealed class ServiceState
{
    public bool Started { get; internal set; }
    public bool Stopping { get; internal set; }
    public string Diagnostic { get; internal set; } = "Starting";
    public bool IsReady => Started && !Stopping && Diagnostic == "Ready";
}

public static class ServiceApplication
{
    public static void AddServices(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var authenticationConfigured = AuthenticationConfigured(configuration);
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.IncludeErrorDetails = false;
            options.RequireHttpsMetadata = true;
            options.MapInboundClaims = false;
            options.TokenValidationParameters.ValidateIssuerSigningKey = true;
            options.TokenValidationParameters.ValidateIssuer = true;
            options.TokenValidationParameters.ValidateAudience = true;
            options.TokenValidationParameters.ValidateLifetime = true;
            options.TokenValidationParameters.RequireSignedTokens = true;
            options.TokenValidationParameters.RequireExpirationTime = true;
            if (authenticationConfigured)
            {
                options.Authority = configuration["Conductor:Authentication:Authority"];
                options.Audience = configuration["Conductor:Authentication:Audience"];
            }
            else
            {
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context => { context.Fail("AuthenticationUnavailable"); return Task.CompletedTask; }
                };
            }
        });
        services.AddAuthorization();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow);
        services.AddSingleton<IAppLoader, AppLoader>();
        services.AddSingleton<IApplicationRuntimeFactory>(provider => new NativeRuntimeFactory(
            DiagnosticLogger(provider.GetRequiredService<ILogger<NativeRuntimeFactory>>()), Path.Combine(environment.ContentRootPath, "logs"),
            configuration.GetSection("Conductor:Logging:AllowedAdapterSlots").Get<string[]>()));
        services.AddSingleton<IApplicationAccess, UnavailableApplicationAccess>();
        services.AddSingleton(provider => new ApplicationHost(provider.GetRequiredService<IAppLoader>(),
            provider.GetRequiredService<IApplicationRuntimeFactory>(), (stage, code, type) =>
                DiagnosticLogger(provider.GetRequiredService<ILogger<ApplicationHost>>())(4,
                    $"HostDiagnostic stage={stage} code={code} exceptionType={type}")));
        services.AddSingleton<ServiceState>();
        services.AddSingleton<TokenCredential>(_ => HostCredentials.Service(configuration["Conductor:ManagedIdentityClientId"]));
        services.AddSingleton(new ServiceOptions(configuration, environment.ContentRootPath, authenticationConfigured));
        services.AddHostedService<ReadinessCheck>();
    }

    public static Func<int, string, bool> DiagnosticLogger(ILogger logger) => (level, line) =>
    {
        try { logger.Log((LogLevel)level, new EventId(), line, null, (text, _) => text); return true; }
        catch { return false; }
    };

    public static void Map(WebApplication app)
    {
        var state = app.Services.GetRequiredService<ServiceState>();
        app.Lifetime.ApplicationStopping.Register(() => state.Stopping = true);
        // Encloses authentication, DI and body binding as well as endpoint execution.
        // Do not log exception objects or permit the Development error page to expose them.
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (BadHttpRequestException)
            {
                if (context.Response.HasStarted) { context.Abort(); return; }
                context.Response.Clear();
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new { code = "InvalidRequest" });
            }
            catch (Exception)
            {
                if (context.Response.HasStarted) { context.Abort(); return; }
                context.Response.Clear();
                context.Response.StatusCode = 500;
                await context.Response.WriteAsJsonAsync(new { code = "HostFailed" });
            }
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/health/live", () => Results.Ok(new { status = "Live" }));
        app.MapGet("/health/ready", () => state.IsReady
            ? Results.Ok(new { status = "Ready" })
            : Results.Json(new { status = "Unready", code = state.Stopping ? "Stopping" : state.Diagnostic }, statusCode: 503));
        app.MapPost("/api/run/configured", async (ConfiguredRunRequest body, HttpContext context,
            ServiceOptions options, IApplicationAccess access, ApplicationHost host, TokenCredential credential,
            IHostApplicationLifetime lifetime) =>
            await Run(options.Configured(body.Plan), context, access, host, credential, lifetime, state)).RequireAuthorization();
        app.MapPost("/api/run/app", async (CallerRunRequest body, HttpContext context,
            IApplicationAccess access, ApplicationHost host, TokenCredential credential, IHostApplicationLifetime lifetime) =>
            await Run(new(body.AppPath, body.Agent, body.Role, body.Plan, body.ContentRoot), context,
                access, host, credential, lifetime, state)).RequireAuthorization();
    }

    private static async Task<IResult> Run(AppRequest request, HttpContext context, IApplicationAccess access,
        ApplicationHost host, TokenCredential credential, IHostApplicationLifetime lifetime, ServiceState state)
    {
        using var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        try
        {
            // No path canonicalization, file access or application composition before authorization.
            if (!await access.AuthorizeAsync(context.User, request, operationCancellation.Token))
                return Results.Json(new { code = "ApplicationAccessUnavailable" }, statusCode: 403);
            if (!state.IsReady)
                return Results.Json(new { code = "HostUnready" }, statusCode: 503);
            var outcome = await host.RunAsync(request, credential, operationCancellation.Token);
            var code = outcome.Status == "Completed" && outcome.CleanupErrorCode is null ? 200
                : outcome.ErrorCode == "NativeRuntimeUnavailable" ? 503
                : outcome.Status == "Cancelled" ? 408
                : outcome.ErrorCode == "RuntimeFailed" || outcome.CleanupErrorCode is not null ? 500 : 400;
            return Results.Json(outcome, statusCode: code);
        }
        catch (OperationCanceledException) when (operationCancellation.IsCancellationRequested)
        { return Results.Json(new { code = "CancellationRequested" }, statusCode: 408); }
        catch (Exception)
        {
            return Results.Json(new { code = "HostFailed" }, statusCode: 500);
        }
    }

    internal static bool AuthenticationConfigured(IConfiguration config) =>
        Uri.TryCreate(config["Conductor:Authentication:Authority"], UriKind.Absolute, out var authorityUri)
        && authorityUri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(authorityUri.UserInfo)
        && string.IsNullOrEmpty(authorityUri.Query) && string.IsNullOrEmpty(authorityUri.Fragment)
        && !string.IsNullOrWhiteSpace(config["Conductor:Authentication:Audience"]);
}

public sealed class ServiceOptions(IConfiguration configuration, string hostContentRoot, bool authenticationConfigured)
{
    public bool AuthenticationConfigured { get; } = authenticationConfigured;
    public AppRequest Configured(string? plan)
    {
        var appPointer = configuration["Conductor:AppPath"] ?? "";
        // Keep unresolved input as data; canonicalization belongs to the authorized loader.
        if (appPointer.Length > 0 && !Path.IsPathRooted(appPointer) && !appPointer.Contains("://", StringComparison.Ordinal))
            appPointer = Path.Combine(hostContentRoot, appPointer);
        return new(appPointer, configuration["Conductor:Agent"], configuration["Conductor:Role"], plan,
            configuration["Conductor:ContentRoot"]);
    }
}

internal sealed class ReadinessCheck(ServiceState state, ServiceOptions options, IApplicationAccess access,
    IApplicationRuntimeFactory factory, IAppLoader loader, TokenCredential credential) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        state.Diagnostic = !options.AuthenticationConfigured ? "AuthenticationUnavailable"
            : !access.IsConfigured ? "ApplicationAccessUnavailable"
            : !factory.IsAvailable ? "NativeRuntimeUnavailable" : "Starting";
        if (state.Diagnostic == "Starting")
        {
            try
            {
                var compositionSelection = await loader.LoadForCompositionAsync(options.Configured(null), cancellationToken);
                await using var startupRuntime = await factory.CreateAsync(compositionSelection, credential, cancellationToken);
                state.Diagnostic = "Ready";
            }
            catch (HostException hostError)
            {
                state.Diagnostic = hostError.Code;
            }
            catch (Exception)
            {
                state.Diagnostic = "BootstrapFailed";
            }
        }
        state.Started = true;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        state.Stopping = true;
        return Task.CompletedTask;
    }
}
