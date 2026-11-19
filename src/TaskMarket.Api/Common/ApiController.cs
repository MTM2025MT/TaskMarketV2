using ErrorOr;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace TaskMarket.Api.Common;

/// <summary>
/// Base controller. Maps ErrorOr errors to ProblemDetails (spec section 14):
/// Validation -> 400, NotFound -> 404, Conflict (invalid state) -> 409, Forbidden -> 403, Unauthorized -> 401,
/// Failure -> 503.
/// </summary>
[ApiController]
[Produces("application/json")]
public abstract class ApiController : ControllerBase
{
    protected IActionResult Problem(IReadOnlyList<Error> errors)
    {
        if (errors.Count == 0)
        {
            return Problem();
        }

        if (errors.All(e => e.Type == ErrorType.Validation))
        {
            var modelState = new ModelStateDictionary();
            foreach (var error in errors)
            {
                modelState.AddModelError(error.Code, error.Description);
            }

            return ValidationProblem(modelState);
        }

        var first = errors[0];
        var statusCode = first.Type switch
        {
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
            ErrorType.Failure => StatusCodes.Status503ServiceUnavailable, // an outside service gave no result (D-077)
            _ => StatusCodes.Status500InternalServerError,
        };

        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode, title: first.Description);
        problem.Extensions["code"] = first.Code;
        return new ObjectResult(problem) { StatusCode = statusCode };
    }
}
