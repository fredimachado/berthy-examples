#:package Aspire.Hosting.AppHost@17.0.0
#:package Aspire.Hosting.Dotnet@17.0.0
#:package Aspire.Hosting.JavaScript@17.0.0
#:package Aspire.Hosting.PostgreSQL@17.0.0
#:package Aspire.Hosting.Redis@17.0.0
#:package Berthy.Aspire.Hosting@0.1.1

var builder = DistributedApplication.CreateBuilder(args);

// aspire publish writes a Berthy manifest; aspire deploy pushes the api image to GHCR and runs berthy deploy.
#pragma warning disable ASPIRECOMPUTE003 // AddContainerRegistry is experimental in Aspire 17
builder.AddContainerRegistry("ghcr", "ghcr.io", "fredimachado");
#pragma warning restore ASPIRECOMPUTE003
builder.AddBerthyProject("todo-dotnet")
    .WithDeployment(builder.Configuration["Berthy:Environment"] ?? "dev")
    .WithRegistryCredential("ghcr.io", "fredimachado", "GHCR_TOKEN")
    // .NET images have no HEALTHCHECK; Berthy needs one or a health setting on each image role.
    .ConfigureManifest(manifest => manifest.Apps["api"].Roles["web"].Health = new() { Uptime = "15s" });

var postgres = builder.AddPostgres("postgres").WithImageTag("17");
var database = postgres.AddDatabase("tododb");
var redis = builder.AddRedis("redis").WithImageTag("7");
if (builder.ExecutionContext.IsPublishMode)
{
    postgres.WithDataVolume("todo-pgdata"); // deployed data survives a recreate; local runs stay throwaway
}

#pragma warning disable ASPIREPIPELINES003 // WithRemoteImageName is experimental in Aspire 17
var api = builder.AddDotnetProject("api", "../Api/Todo.Api.csproj")
    .WithReference(database)
    .WithReference(redis)
    .WaitFor(database)
    .WaitFor(redis)
    .WithHttpHealthCheck("/health") // Aspire waits on it locally; deployed, it becomes the Berthy readiness check
    .WithRemoteImageName("todo-dotnet-api");
#pragma warning restore ASPIREPIPELINES003

// Deployed, the api image serves the built page from wwwroot and Berthy runs "migrate" as a pre_deploy hook
// (berthy.<env>.yml). migrate and the Vite dev server exist only when the AppHost runs locally.
if (builder.ExecutionContext.IsRunMode)
{
    // Gate tests: HoldMigrateUntilStarted=true → migrate waits for an explicit start (ColdStart ordering).
    var holdMigrate = string.Equals(
        builder.Configuration["HoldMigrateUntilStarted"],
        "true",
        StringComparison.OrdinalIgnoreCase);

    var migrate = builder.AddDotnetProject(
            "migrate",
            "../Api/Todo.Api.csproj",
            options => options.ExcludeLaunchProfile = true)
        .WithArgs(context => context.Args.Add("migrate"))
        .WithReference(database)
        .WaitFor(database);

    if (holdMigrate)
    {
        migrate = migrate.WithExplicitStart();
    }

    api.WaitForCompletion(migrate);

    builder.AddViteApp("web", "../web")
        .WithReference(api)
        .WithEnvironment("API_HTTP", api.GetEndpoint("http"))
        .WithHttpHealthCheck("/")
        .WaitFor(api);
}

builder.Build().Run();
