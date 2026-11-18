using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using TaskMarket.Infrastructure.Persistence;

namespace TaskMarket.Api.Common;

/// <summary>Maps database conflicts (concurrent change, unique-index race) to 409 ProblemDetails (D-043).</summary>
internal sealed class DatabaseConflictExceptionHandler(IProblemDetailsService problemDetails, ILogger<DatabaseConflictExceptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (!DatabaseConflict.IsConflict(exception))
        {
            return false;
        }

        logger.LogInformation(exception, "Database conflict on {Path}", httpContext.Request.Path);
        httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "The resource was changed by another request. Reload it and try again.",
                Extensions = { ["code"] = "Concurrency.Conflict" },
            },
        });
    }
}
