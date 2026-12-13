using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using SovereignTrust.Conductor.Hosting;
using SovereignTrust.Conductor.ServiceHost;
using Xunit;

namespace Conductor.Tests;

public class ServiceHostTests
{
    [Theory]
    [InlineData("null", "application/json", 400)]
    [InlineData("[]", "application/json", 400)]
    [InlineData("{\"plan\":12}", "application/json", 400)]
    [InlineData("{}", "text/plain", 415)]
    public async Task DocumentedBodyBoundariesRejectWithoutExecution(string body, string contentType, int status)
    {
        using var fixture = new Fixture();
        await using var server = await ApiFixture.Start(fixture);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/run/configured")
        { Content = new StringContent(body, System.Text.Encoding.UTF8, contentType) };
        request.Headers.Authorization = new("Bearer", server.Token());
        var response = await server.Client.SendAsync(request);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(0, server.Runtime.Executes);
    }

    [Fact]
    public async Task MissingBodyAndAbsentOrNullAppPointerAreBadRequests()
    {
        using var fixture = new Fixture();
        await using var server = await ApiFixture.Start(fixture);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/run/configured");
        request.Headers.Authorization = new("Bearer", server.Token());
        Assert.Equal(HttpStatusCode.BadRequest, (await server.Client.SendAsync(request)).StatusCode);
        foreach (var body in new object[] { new { }, new { appPath = (string?)null } })
        {
            var response = await server.Post("/api/run/app", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var outcome = await response.Content.ReadFromJsonAsync<HostOutcome>();
            Assert.Equal("AppPathRequired", outcome!.ErrorCode);
        }
        Assert.Equal(0, server.Runtime.Executes);
    }

    [Fact]
    public async Task DocumentedResponseShapesMatchActualHealthOutcomeAndDenial()
    {
        using var fixture = new Fixture();
        var runtime = new ControlledRuntime { Execute = _ => Task.FromResult(new RuntimeResult(true, true, null)) };
        await using (var server = await ApiFixture.Start(fixture, runtime: runtime))
        {
            var response = await server.Post("/api/run/configured", new { });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            DeliveryContractTests.AssertDocumentedShape(body.RootElement, "HostOutcome");
            Assert.True(body.RootElement.GetProperty("hasResult").GetBoolean());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, body.RootElement.GetProperty("result").ValueKind);
            Assert.Equal("Completed", body.RootElement.GetProperty("status").GetString());
            response = await server.Client.GetAsync("/health/live");
            using var live = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            DeliveryContractTests.AssertDocumentedShape(live.RootElement, "HealthStatus");
        }
        await using var denied = await ApiFixture.Start(fixture, grant: false);
        var forbidden = await denied.Post("/api/run/app", new { appPath = fixture.AppPath });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var code = await System.Text.Json.JsonDocument.ParseAsync(await forbidden.Content.ReadAsStreamAsync());
        DeliveryContractTests.AssertDocumentedShape(code.RootElement, "CodeError");
        Assert.Equal("ApplicationAccessUnavailable", code.RootElement.GetProperty("code").GetString());
        var health = await denied.Client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, health.StatusCode);
        using var unready = await System.Text.Json.JsonDocument.ParseAsync(await health.Content.ReadAsStreamAsync());
        DeliveryContractTests.AssertDocumentedShape(unready.RootElement, "Unready");
        Assert.Equal("ApplicationAccessUnavailable", unready.RootElement.GetProperty("code").GetString());
        Assert.Equal(0, denied.Loader.Loads);
    }

    [Theory]
    [InlineData("http://insecure.invalid")]
    [InlineData("https://user:SECRET@authority.invalid")]
    [InlineData("https://authority.invalid?secret=SECRET")]
    [InlineData("https://authority.invalid/#SECRET")]
    public async Task InvalidAuthorityFailsClosedWithoutNetworkOrSensitiveError(string authority)
    {
        using var fixture = new Fixture();
        await using var server = await ApiFixture.Start(fixture, authority: authority);
        var response = await server.Post("/api/run/configured", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, server.Loader.Loads);
        var health = await server.Client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, health.StatusCode);
        Assert.DoesNotContain("SECRET", await health.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task InvalidManagedIdentityConfigurationFailsStartupWithSanitizedDiagnostic()
    {
        using var fixture = new Fixture();
        var error = await Assert.ThrowsAsync<HostException>(() => ApiFixture.Start(fixture, clientId: "SECRET-invalid-client-id"));
        Assert.Equal("InvalidManagedIdentityClientId", error.Code);
        Assert.DoesNotContain("SECRET", error.Message);
    }
    [Fact]
    public async Task DevelopmentBindingFailureHasSanitizedBody()
    {
        using var fixture = new Fixture();
        await using var server = await ApiFixture.Start(fixture, bindingFailure: true);
        var response = await server.Post("/api/run/configured", new { });
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("HostFailed", body);
        Assert.DoesNotContain("SECRET", body);
        Assert.DoesNotContain("Exception", body);
        Assert.DoesNotContain("at ", body);
    }
    [Theory]
    [InlineData("missing")]
    [InlineData("tampered")]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("expired")]
    public async Task RealJwtMiddlewareRejectsInvalidCredentials(string variant)
    {
        using var fixture = new Fixture();
        await using var server = await ApiFixture.Start(fixture);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/run/configured") { Content = JsonContent.Create(new { }) };
        if (variant != "missing") request.Headers.Authorization = new("Bearer", server.Token(variant));
        var response = await server.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, server.Runtime.Executes);
    }

    [Fact]
    public async Task BothModesUseSharedSelectionAndPreserveResultPresence_WithoutLeakingConfiguration()
    {
        using var fixture = new Fixture();
        var runtime = new ControlledRuntime { Execute = _ => Task.FromResult(new RuntimeResult(true, true, false)) };
        await using var server = await ApiFixture.Start(fixture, runtime: runtime, configuredRole: "other");
        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("/health/ready")).StatusCode);
        var response = await server.Post("/api/run/configured", new { plan = "alternate" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("other", runtime.Selection!.RoleName);
        var result = await response.Content.ReadFromJsonAsync<HostOutcome>();
        Assert.True(result!.HasResult);
        Assert.Equal("False", result.Result!.ToString());
        using var second = new Fixture();
        response = await server.Post("/api/run/app", new { appPath = second.AppPath, agent = "agent", role = "first", plan = "entry" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(second.AppPath, runtime.Selection!.AppPath);
        Assert.Equal("first", runtime.Selection.RoleName);
        Assert.Equal(2, runtime.Executes);
        Assert.Equal(3, runtime.Disposes); // startup composition check plus two independent operations
        Assert.DoesNotContain("UNEXECUTED", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public async Task ProductionAccessDeniesBeforeAnyLoaderOrFactoryCall_EvenWithValidJwt()
    {
        using var fixture = new Fixture();
        await using var server = await ApiFixture.Start(fixture, grant: false);
        var response = await server.Post("/api/run/app", new { appPath = "Z:/PRIVATE/SECRET/not-readable.json" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("ApplicationAccessUnavailable", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, server.Loader.Loads);
        Assert.Equal(0, server.Runtime.Creates);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await server.Client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public async Task MissingAuthConfigurationCannotAuthenticate_AndNativeUnavailableCannotBeReady()
    {
        using var fixture = new Fixture();
        await using (var missingAuth = await ApiFixture.Start(fixture, authenticationConfigured: false))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await missingAuth.Post("/api/run/configured", new { })).StatusCode);
            Assert.Equal(0, missingAuth.Loader.Loads);
            Assert.Contains("AuthenticationUnavailable", await (await missingAuth.Client.GetAsync("/health/ready")).Content.ReadAsStringAsync());
        }
        await using var unavailable = await ApiFixture.Start(fixture, nativeUnavailable: true);
        Assert.Contains("NativeRuntimeUnavailable", await (await unavailable.Client.GetAsync("/health/ready")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await unavailable.Post("/api/run/configured", new { })).StatusCode);
        Assert.Equal(0, unavailable.Loader.Loads);
    }

    [Fact]
    public async Task InvalidStartupOrBootstrapStaysUnready_WithoutSecretErrorDetail()
    {
        using var invalid = new Fixture("{}");
        await using (var badApp = await ApiFixture.Start(invalid))
        {
            Assert.Contains("UnsupportedSchema", await (await badApp.Client.GetAsync("/health/ready")).Content.ReadAsStringAsync());
            Assert.Equal(0, badApp.Runtime.Executes);
        }
        using var fixture = new Fixture();
        await using var failed = await ApiFixture.Start(fixture, runtime: new ControlledRuntime { ThrowCreate = true });
        var health = await failed.Client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, health.StatusCode);
        Assert.Contains("BootstrapFailed", await health.Content.ReadAsStringAsync());
        Assert.DoesNotContain("SECRET", await health.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task InvalidRequestAndRuntimeFailureAreSanitizedAndDoNotExecuteUnexpectedly()
    {
        using var fixture = new Fixture();
        var runtime = new ControlledRuntime();
        await using var server = await ApiFixture.Start(fixture, runtime: runtime);
        Assert.Equal(HttpStatusCode.BadRequest, (await server.Post("/api/run/configured", new { plan = "phase" })).StatusCode);
        Assert.Equal(0, runtime.Executes);
        server.Client.DefaultRequestHeaders.Authorization = new("Bearer", server.Token());
        var badJson = await server.Client.PostAsync("/api/run/app", new StringContent("{", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await server.Post("/api/run/configured", new { unknownOption = "SECRET" })).StatusCode);
        runtime.Execute = _ => throw new Exception("SECRET provider content");
        var response = await server.Post("/api/run/configured", new { });
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("SECRET", await response.Content.ReadAsStringAsync());
        Assert.Equal(2, runtime.Disposes); // prepared and failed operation
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestAbortOrHostStopForwardsCancellationAndDisposes(bool stopHost)
    {
        using var fixture = new Fixture();
        var runtime = new ControlledRuntime { Execute = async token => { await Task.Delay(Timeout.Infinite, token); return new(true); } };
        await using var server = await ApiFixture.Start(fixture, runtime: runtime);
        using var cancel = new CancellationTokenSource();
        var run = server.Post("/api/run/configured", new { }, cancel.Token);
        await runtime.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (stopHost) server.App.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        else cancel.Cancel();
        try
        {
            var response = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HttpStatusCode.RequestTimeout, response.StatusCode);
        }
        catch (OperationCanceledException) when (!stopHost) { }
        await runtime.OperationDisposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, runtime.Disposes);
        if (stopHost)
        {
            Assert.False(server.App.Services.GetRequiredService<ServiceState>().IsReady);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await server.Post("/api/run/configured", new { })).StatusCode);
            Assert.Equal(1, runtime.Executes);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"Default\":false")]
    public async Task ExplicitRequestPlanWorksWithoutPlanDefault_StartupDoesNotSelectAnEntry(string flag)
    {
        using var fixture = new Fixture(Fixture.Json.Replace(",\"Default\":true,\"Phases\"", flag + ",\"Phases\""));
        await using var server = await ApiFixture.Start(fixture);
        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await server.Post("/api/run/configured", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.Post("/api/run/configured", new { plan = "entry" })).StatusCode);
        Assert.Equal(1, server.Runtime.Executes);
    }

    private sealed class GrantFixtureAccess : IApplicationAccess
    {
        public bool IsConfigured => true;
        public ValueTask<bool> AuthorizeAsync(ClaimsPrincipal caller, AppRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult(caller.Identity?.IsAuthenticated == true);
    }

    private sealed class ApiFixture(WebApplication app, HttpClient client, RSA key, ControlledRuntime runtime, SpyLoader loader) : IAsyncDisposable
    {
        public WebApplication App { get; } = app;
        public HttpClient Client { get; } = client;
        public ControlledRuntime Runtime { get; } = runtime;
        public SpyLoader Loader { get; } = loader;
        private const string Issuer = "https://local-token-fixture.invalid";
        private const string Audience = "controlled-host-test";

        public static async Task<ApiFixture> Start(Fixture fixture, bool grant = true, bool authenticationConfigured = true,
            bool nativeUnavailable = false, ControlledRuntime? runtime = null, string? configuredRole = null,
            bool bindingFailure = false, string? authority = null, string? clientId = null)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ContentRootPath = fixture.DirectoryPath });
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Conductor:AppPath"] = fixture.AppPath,
                ["Conductor:Role"] = configuredRole,
                ["Conductor:Authentication:Authority"] = authenticationConfigured ? authority ?? Issuer : null,
                ["Conductor:Authentication:Audience"] = authenticationConfigured ? Audience : null,
                ["Conductor:ManagedIdentityClientId"] = clientId
            });
            ServiceApplication.AddServices(builder.Services, builder.Configuration, builder.Environment);
            runtime ??= new ControlledRuntime();
            var loader = new SpyLoader();
            builder.Services.Replace(ServiceDescriptor.Singleton<IAppLoader>(loader));
            if (!nativeUnavailable) builder.Services.Replace(ServiceDescriptor.Singleton<IApplicationRuntimeFactory>(runtime));
            else builder.Services.Replace(ServiceDescriptor.Singleton<IApplicationRuntimeFactory>(new UnavailableRuntimeFactory()));
            if (grant) builder.Services.Replace(ServiceDescriptor.Singleton<IApplicationAccess>(new GrantFixtureAccess()));
            if (bindingFailure) builder.Services.Replace(ServiceDescriptor.Singleton<ApplicationHost>(_ =>
                throw new InvalidOperationException("SECRET dependency binding failure")));
            var key = RSA.Create(2048);
            builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                // Real validation with deterministic local keys; no authority discovery/network or fake auth handler.
                var signingKey = new RsaSecurityKey(key) { KeyId = "controlled-fixture" };
                var config = new OpenIdConnectConfiguration { Issuer = Issuer };
                config.SigningKeys.Add(signingKey);
                options.Authority = null;
                options.MetadataAddress = "";
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(config);
                options.TokenValidationParameters.ValidIssuer = Issuer;
                options.TokenValidationParameters.ValidAudience = Audience;
                options.TokenValidationParameters.IssuerSigningKey = signingKey;
                options.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
            });
            var app = builder.Build();
            ServiceApplication.Map(app);
            try { await app.StartAsync(); }
            catch { await app.DisposeAsync(); key.Dispose(); throw; }
            return new(app, app.GetTestClient(), key, runtime, loader);
        }

        public string Token(string variant = "valid")
        {
            using var other = variant == "tampered" ? RSA.Create(2048) : null;
            var token = new JwtSecurityToken(variant == "issuer" ? "https://wrong.invalid" : Issuer,
                variant == "audience" ? "wrong" : Audience, [new Claim("sub", "controlled-caller")],
                DateTime.UtcNow.AddMinutes(-10), variant == "expired" ? DateTime.UtcNow.AddMinutes(-1) : DateTime.UtcNow.AddMinutes(5),
                new SigningCredentials(new RsaSecurityKey(other ?? key) { KeyId = "controlled-fixture" }, SecurityAlgorithms.RsaSha256));
            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        public Task<HttpResponseMessage> Post(string route, object body, CancellationToken cancellationToken = default)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
            return Client.SendAsync(request, cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
            key.Dispose();
        }
    }
}
