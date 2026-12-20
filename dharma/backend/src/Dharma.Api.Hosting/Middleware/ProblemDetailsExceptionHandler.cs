using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Dharma.Api.Hosting.Middleware;

public sealed partial class ProblemDetailsExceptionHandler : IExceptionHandler
{
    private readonly ILogger<ProblemDetailsExceptionHandler> logger;

    public ProblemDetailsExceptionHandler(ILogger<ProblemDetailsExceptionHandler> logger)
    {
        this.logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        LogUnhandledRequestFailure(exception, httpContext.Request.Path);
        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        // The exception middleware has cleared every header that was set before the failure.
        httpContext.Response.Headers["X-Correlation-ID"] = httpContext.TraceIdentifier;
        await Results.Problem(
            statusCode: httpContext.Response.StatusCode,
            title: "Request failed",
            type: "https://api.dharma.local/problems/request-failed",
            instance: httpContext.Request.Path,
            extensions: new Dictionary<string, object?> { ["correlationId"] = httpContext.TraceIdentifier })
            .ExecuteAsync(httpContext);
        return true;
    }

    [LoggerMessage(EventId = 1000, Level = LogLevel.Error, Message = "Unhandled request failure for {Path}")]
    private partial void LogUnhandledRequestFailure(Exception exception, string path);
}
