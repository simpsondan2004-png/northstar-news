var builder = DistributedApplication.CreateBuilder(args);

// Dev PostgreSQL, matching docker-compose.yml's major version. The container and its volume outlive the AppHost,
// so data survives restarts; the generated password is kept in this project's user-secrets.
var postgres = builder.AddPostgres("postgres")
    .WithImageTag("17")
    .WithDataVolume("northstar-aspire-pgdata")
    .WithLifetime(ContainerLifetime.Persistent)
    // Database browser, preconfigured with this server's connection. Its URL is in the dashboard.
    .WithDbGate();

// Injected as ConnectionStrings__northstar; configuration keys are case-insensitive, so it overrides
// ConnectionStrings:Northstar from appsettings.Development.json. The API migrates and seeds on startup.
var db = postgres.AddDatabase("northstar");

// The API keeps its own user-secrets (e.g. Anthropic:ApiKey) because it still runs in Development.
var api = builder.AddDotnetProject("api", "../Northstar.Api/Northstar.Api.csproj", o => o.LaunchProfileName = "http")
    .WithReference(db)
    .WaitFor(db)
    .WithHttpHealthCheck("/api/health");

// vite.config.ts proxies /api to NORTHSTAR_API, so the browser keeps a single origin (same-site cookies, no CORS).
builder.AddViteApp("frontend", "../../../frontend")
    .WithEnvironment("NORTHSTAR_API", api.GetEndpoint("http"))
    .WaitFor(api)
    .WithExternalHttpEndpoints();

builder.Build().Run();
