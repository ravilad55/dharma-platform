using Dharma.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Api.Reservations;
using Dharma.Identity.Application;
using Dharma.Infrastructure;
using Dharma.Infrastructure.Persistence;

// Dharma.Api: the customer-facing API. Admin and shop-owner operations live in Dharma.Admin.Api,
// which shares the same modules, infrastructure and database but accepts only its own token audience.
var hostOptions = new DharmaHostOptions("Dharma API", "Dharma Spiritual-Services Platform API", AuthClient.Customer);

var builder = WebApplication.CreateBuilder(args);
builder.AddDharmaHost(hostOptions);
builder.Services.AddCustomerAuthorization();
builder.Services.AddDharmaInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddReservationExpiry();

var app = builder.Build();

if (app.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Default")))
    await app.Services.MigrateAndSeedDevelopmentDatabaseAsync();

app.UseDharmaHost(hostOptions);
app.Run();

public partial class Program;
