using Dharma.Api.Authorization;
using Dharma.Api.Food;
using Dharma.Api.Hosting;
using Dharma.Api.Payments;
using Dharma.Api.Poojas;
using Dharma.Api.Reservations;
using Dharma.Identity.Application;
using Dharma.Infrastructure;
using Dharma.Infrastructure.Persistence;

// Dharma.Api: the customer-facing API. Admin and shop-owner operations live in Dharma.Admin.Api,
// which shares the same modules, infrastructure and database but accepts only its own token audience.
// It never runs migrations or seeders, in any environment: only the separate dharma-migrate command does.
var hostOptions = new DharmaHostOptions("Dharma API", "Dharma Spiritual-Services Platform API", AuthClient.Customer);

var builder = WebApplication.CreateBuilder(args);
builder.AddDharmaHost(hostOptions);
builder.Services.AddCustomerAuthorization();
builder.Services.AddDharmaInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddReservationExpiry();
builder.Services.AddFoodPayments();
builder.Services.AddFoodOrderWorker();
builder.Services.AddFoodCatalogueHttp(builder.Configuration);
builder.Services.AddPublicPoojas(builder.Configuration);
builder.Services.AddPoojaBookingWorker();

var app = builder.Build();

await app.Services.CheckDatabaseSchemaAsync();

app.UseDharmaHost(hostOptions);
app.UsePublicPoojas();
app.UseFoodCatalogueHttp();
app.Run();

public partial class Program;
