using Microsoft.AspNetCore.Diagnostics;

namespace MarketData.Api.Middleware;

public sealed class ApiExceptionHandler(
    ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not ArgumentException
            and not InvalidOperationException
            and not KeyNotFoundException)
        {
            return false;
        }

        logger.LogWarning(exception, "Rejected invalid market-data request.");
        var status = exception is KeyNotFoundException
            ? StatusCodes.Status404NotFound
            : StatusCodes.Status400BadRequest;
        httpContext.Response.StatusCode = status;
        httpContext.Response.ContentType = "application/problem+json";
        await Results.Problem(
            title: status == StatusCodes.Status404NotFound
                ? "Market-data resource not found"
                : "Invalid market-data request",
            detail: status == StatusCodes.Status404NotFound
                ? "The requested archive partition does not exist."
                : "The supplied instrument, resolution, or time range is invalid.",
            statusCode: status,
            instance: httpContext.Request.Path).ExecuteAsync(httpContext);
        return true;
    }
}
