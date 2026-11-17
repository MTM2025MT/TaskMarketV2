using System.Diagnostics;
using ErrorOr;
using Mediator;
using Microsoft.Extensions.Logging;

namespace TaskMarket.Application.Common.Behaviors;

public sealed class LoggingBehavior<TMessage, TResponse>(ILogger<LoggingBehavior<TMessage, TResponse>> logger)
    : IPipelineBehavior<TMessage, TResponse>
    where TMessage : notnull, IMessage
{
    public async ValueTask<TResponse> Handle(
        TMessage message, MessageHandlerDelegate<TMessage, TResponse> next, CancellationToken cancellationToken)
    {
        var name = typeof(TMessage).Name;
        var stopwatch = Stopwatch.StartNew();
        var response = await next(message, cancellationToken);
        stopwatch.Stop();

        if (response is IErrorOr { IsError: true, Errors: { } errors })
        {
            logger.LogInformation(
                "{Message} returned errors in {ElapsedMs} ms: {Errors}",
                name, stopwatch.ElapsedMilliseconds, string.Join(", ", errors.Select(e => e.Code)));
        }
        else
        {
            logger.LogDebug("{Message} handled in {ElapsedMs} ms", name, stopwatch.ElapsedMilliseconds);
        }

        return response;
    }
}
