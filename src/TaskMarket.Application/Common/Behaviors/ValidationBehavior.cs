using ErrorOr;
using FluentValidation;
using Mediator;

namespace TaskMarket.Application.Common.Behaviors;

/// <summary>Runs FluentValidation validators and turns failures into ErrorOr validation errors (400).</summary>
public sealed class ValidationBehavior<TMessage, TResponse>(IEnumerable<IValidator<TMessage>> validators)
    : IPipelineBehavior<TMessage, TResponse>
    where TMessage : notnull, IMessage
{
    public async ValueTask<TResponse> Handle(
        TMessage message, MessageHandlerDelegate<TMessage, TResponse> next, CancellationToken cancellationToken)
    {
        var validatorList = validators as IValidator<TMessage>[] ?? validators.ToArray();
        if (validatorList.Length == 0)
        {
            return await next(message, cancellationToken);
        }

        var context = new ValidationContext<TMessage>(message);
        var results = await Task.WhenAll(validatorList.Select(v => v.ValidateAsync(context, cancellationToken)));
        var failures = results.SelectMany(r => r.Errors).Where(f => f is not null).ToList();
        if (failures.Count == 0)
        {
            return await next(message, cancellationToken);
        }

        if (!typeof(IErrorOr).IsAssignableFrom(typeof(TResponse)))
        {
            throw new ValidationException(failures);
        }

        var errors = failures.ConvertAll(f => Error.Validation(f.PropertyName, f.ErrorMessage));

        // ErrorOr<T> has an implicit conversion from List<Error>.
        return (TResponse)(dynamic)errors;
    }
}
