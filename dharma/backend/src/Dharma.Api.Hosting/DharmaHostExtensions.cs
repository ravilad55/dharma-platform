using System.Security.Cryptography;
using System.Text;
using Dharma.Api.Hosting.Configuration;
using Dharma.Api.Hosting.Middleware;
using Dharma.Identity.Application;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

namespace Dharma.Api.Hosting;

/// <summary>Host settings that differ between the customer and admin API.</summary>
/// <param name="Title">Swagger and root-endpoint name.</param>
/// <param name="Description">Swagger description.</param>
/// <param name="Client">Which login flow and token audience the host serves.</param>
public sealed record DharmaHostOptions(string Title, string Description, AuthClient Client);

/// <summary>
/// Composition shared by both API hosts. Each host calls <see cref="AddDharmaHost"/> and
/// <see cref="UseDharmaHost"/>, then adds its own controllers, policies and modules.
/// </summary>
public static class DharmaHostExtensions
{
    public static WebApplicationBuilder AddDharmaHost(this WebApplicationBuilder builder, DharmaHostOptions options)
    {
        EnsureSigningKey(builder);

        // The host, not configuration, decides which client it serves. Configuration supplies the
        // audience value for the environment; the admin host refuses the customer audience.
        builder.Services.PostConfigure<AuthPolicyOptions>(policy => policy.Client = options.Client);
        var authPolicy = builder.Configuration.GetSection("Authentication").Get<AuthPolicyOptions>() ?? new AuthPolicyOptions();
        if (string.IsNullOrWhiteSpace(authPolicy.Audience))
            throw new InvalidOperationException("Authentication:Audience must be configured.");
        if (options.Client == AuthClient.Admin && authPolicy.Audience == AuthPolicyOptions.CustomerAudience)
            throw new InvalidOperationException("The admin API must not use the customer token audience.");

        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<ProblemDetailsExceptionHandler>();
        builder.Services.AddDharmaCors(builder.Configuration, builder.Environment);
        builder.Services.AddControllers();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(swagger => ConfigureSwagger(swagger, options));
        builder.Services.AddHealthChecks();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(jwt =>
        {
            jwt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = authPolicy.Issuer,
                // Each host accepts only its own audience, so a token issued for the other API is rejected.
                ValidateAudience = true,
                ValidAudience = authPolicy.Audience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(authPolicy.SigningKey)),
                NameClaimType = System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub,
                RoleClaimType = System.Security.Claims.ClaimTypes.Role
            };
        });
        return builder;
    }

    public static WebApplication UseDharmaHost(this WebApplication app, DharmaHostOptions options)
    {
        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI(swagger =>
            {
                swagger.SwaggerEndpoint("/swagger/v1/swagger.json", $"{options.Title} v1");
                swagger.RoutePrefix = "swagger";
            });
        }

        app.UseExceptionHandler();
        app.UseCors(CorsConfiguration.PolicyName);
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseStatusCodePages(async statusCodeContext =>
        {
            var response = statusCodeContext.HttpContext.Response;
            var request = statusCodeContext.HttpContext.Request;
            if (response.StatusCode == StatusCodes.Status404NotFound && request.Path.StartsWithSegments("/api"))
            {
                await Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Resource not found",
                    type: "https://api.dharma.local/problems/not-found",
                    instance: request.Path,
                    extensions: new Dictionary<string, object?> { ["correlationId"] = request.HttpContext.TraceIdentifier })
                    .ExecuteAsync(request.HttpContext);
            }
        });

        app.MapControllers();
        app.MapGet("/api/v1", () => TypedResults.Ok(new { name = options.Title, version = "v1" })).AllowAnonymous();
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready").AllowAnonymous();
        return app;
    }

    private static void EnsureSigningKey(WebApplicationBuilder builder)
    {
        if (!string.IsNullOrWhiteSpace(builder.Configuration["Authentication:SigningKey"])) return;
        if (builder.Environment.IsProduction())
            throw new InvalidOperationException("Authentication:SigningKey must be configured in production.");

        // Unchanged existing behaviour outside Production: a random per-process key.
        builder.Configuration["Authentication:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    }

    private static void ConfigureSwagger(Swashbuckle.AspNetCore.SwaggerGen.SwaggerGenOptions swagger, DharmaHostOptions options)
    {
        swagger.SwaggerDoc("v1", new OpenApiInfo { Title = options.Title, Version = "v1", Description = options.Description });
        swagger.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Description = "JWT Authorization header using the Bearer scheme. Enter 'Bearer' [space] and then your token in the text input below. Example: \"Bearer 12345abcdef\""
        });
        swagger.AddSecurityRequirement(new OpenApiSecurityRequirement
        {
            {
                new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } },
                Array.Empty<string>()
            }
        });
    }
}
