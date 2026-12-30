using Dharma.Admin.Api.Authorization;
using Dharma.Admin.Api.Food;
using Dharma.Admin.Api.Operations;
using Dharma.Api.Hosting;
using Dharma.Identity.Application;
using Dharma.Infrastructure;
using Dharma.Infrastructure.Persistence;

// Dharma.Admin.Api: admin and shop-owner API. It reuses the Identity module, the business modules and
// Dharma.Infrastructure (one DharmaDbContext, one MySQL database) and accepts only the admin token
// audience. It never runs migrations or seeders, in any environment: only the separate dharma-migrate
// command does.
var hostOptions = new DharmaHostOptions("Dharma Admin API", "Dharma administration and shop-owner API", AuthClient.Admin);

// `bootstrap-admin` runs a one-off operator command instead of the web server (see AdminBootstrapCommand).
var bootstrapCommand = AdminBootstrapCommand.TryParse(args);
// `admin-credentials` gives an administrator a username and password, or rotates it (see AdminCredentialsCommand).
var credentialsCommand = AdminCredentialsCommand.TryParse(args);
var builder = WebApplication.CreateBuilder(bootstrapCommand is null && credentialsCommand is null ? args : []);
builder.AddDharmaHost(hostOptions);
builder.Services.AddAdminAuthorization();
// Reads only the five inventory request bodies (InventoryJsonInputFormatter.CanReadType); every other body keeps the framework's formatter.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(mvc => mvc.InputFormatters.Insert(0, new Dharma.Admin.Api.Controllers.InventoryJsonInputFormatter()));
builder.Services.AddDharmaInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddFoodOrderLimits(builder.Configuration);

var app = builder.Build();

if (bootstrapCommand is not null)
{
    if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Default")))
    {
        Console.Error.WriteLine($"[{AdminBootstrapCommand.Name}] A database connection string is required; refusing to bootstrap into in-memory storage.");
        Environment.ExitCode = 1;
        return;
    }

    Environment.ExitCode = await bootstrapCommand.RunAsync(app.Services, Console.Out);
    return;
}

if (credentialsCommand is not null)
{
    if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Default")))
    {
        Console.Error.WriteLine($"[{AdminCredentialsCommand.Name}] A database connection string is required; refusing to write credentials into in-memory storage.");
        Environment.ExitCode = 1;
        return;
    }

    Environment.ExitCode = await credentialsCommand.RunAsync(app.Services, new ConsolePasswordInput(Console.Error), Console.Out);
    return;
}

await app.Services.CheckDatabaseSchemaAsync();

app.UseDharmaHost(hostOptions);
// After the sign-in: the limit belongs to a user.
app.UseRateLimiter();
app.Run();

public partial class Program;
