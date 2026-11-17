namespace TaskMarket.Application.Common.Abstractions;

/// <summary>Time abstraction so rules can be tested (spec section 5).</summary>
public interface IClock
{
    DateTime UtcNow { get; }
}
