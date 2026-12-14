using Dharma.Admin.Api.Authorization;
using Dharma.Admin.Api.Operations;
using Dharma.Api.Hosting;
using Dharma.Identity.Application;
using Dharma.Infrastructure;

// Dharma.Admin.Api: admin and shop-owner API. It reuses the Identity module, the business modules and
// Dharma.Infrastructure (one DharmaDbContext, one MySQL database) and accepts only the admin token
// audience. It never runs migrations or seeders: schema changes are applied by the customer API in
// Development and by the deployment pipeline elsewhere.
var hostOptions = new DharmaHostOptions("Dharma Admin API", "Dharma administration and shop-owner API", AuthClient.Admin);

// `bootstrap-admin` runs a one-off operator command instead of the web server (see AdminBootstrapCommand).
var bootstrapCommand = AdminBootstrapCommand.TryParse(args);
var builder = WebApplication.CreateBuilder(bootstrapCommand is null ? args : []);
builder.AddDharmaHost(hostOptions);
builder.Services.AddAdminAuthorization();
builder.Services.AddDharmaInfrastructure(builder.Configuration, builder.Environment);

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

app.UseDharmaHost(hostOptions);
app.Run();

public partial class Program;
