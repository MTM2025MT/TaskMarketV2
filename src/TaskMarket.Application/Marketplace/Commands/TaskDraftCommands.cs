using ErrorOr;
using FluentValidation;
using Mediator;
using Microsoft.Extensions.Options;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Options;
using TaskMarket.Application.Marketplace.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Marketplace;

namespace TaskMarket.Application.Marketplace.Commands;

/// <summary>1.1 Customer CreateTaskDraft -> TaskDraftCreated.</summary>
public sealed record CreateTaskDraft(
    Guid CustomerAccountId,
    string Title,
    string? Description,
    int? CategoryId,
    string? City,
    string? Street,
    string? Building,
    string? AddressDetails,
    DateTime? ScheduledDateUtc,
    decimal? Budget,
    IReadOnlyList<string> PhotoUrls) : ICommand<ErrorOr<CreateTaskDraftResult>>, ITaskDraftInput;

public sealed record CreateTaskDraftResult(Guid TaskId);

/// <summary>Customer UpdateTaskDraft -> TaskDraftUpdated (D-036, ⚠ not in spec section 7). Draft only.</summary>
public sealed record UpdateTaskDraft(
    Guid CustomerAccountId,
    Guid TaskId,
    string Title,
    string? Description,
    int? CategoryId,
    string? City,
    string? Street,
    string? Building,
    string? AddressDetails,
    DateTime? ScheduledDateUtc,
    decimal? Budget,
    IReadOnlyList<string> PhotoUrls) : ICommand<ErrorOr<Success>>, ITaskDraftInput;

/// <summary>1.10 Customer PublishTask -> TaskPublished (triggers P5, P6).</summary>
public sealed record PublishTask(Guid CustomerAccountId, Guid TaskId) : ICommand<ErrorOr<Success>>;

/// <summary>Fields shared by CreateTaskDraft and UpdateTaskDraft.</summary>
public interface ITaskDraftInput
{
    string Title { get; }
    string? Description { get; }
    int? CategoryId { get; }
    string? City { get; }
    string? Street { get; }
    string? Building { get; }
    string? AddressDetails { get; }
    DateTime? ScheduledDateUtc { get; }
    decimal? Budget { get; }
    IReadOnlyList<string> PhotoUrls { get; }

    TaskDetails ToDetails() =>
        new(Title, Description, CategoryId, City, Street, Building, AddressDetails, ScheduledDateUtc, Budget, PhotoUrls);
}

public sealed class TaskDraftInputValidator : AbstractValidator<ITaskDraftInput>
{
    public TaskDraftInputValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(4000);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.Street).MaximumLength(200);
        RuleFor(x => x.Building).MaximumLength(100);
        RuleFor(x => x.AddressDetails).MaximumLength(500);
        RuleFor(x => x.Budget).GreaterThan(0).When(x => x.Budget is not null);
        RuleFor(x => x.PhotoUrls).NotNull().Must(p => p.Count <= TaskItem.MaxPhotos)
            .WithMessage($"At most {TaskItem.MaxPhotos} photos.");
        RuleForEach(x => x.PhotoUrls).NotEmpty().MaximumLength(2000);
    }
}

internal static class TaskDraftRules
{
    public static async Task<ErrorOr<Success>> EnsureCategoryExists(
        IServiceCategoryLookup categories, int? categoryId, CancellationToken cancellationToken) =>
        categoryId is null || await categories.AllExistAsync([categoryId.Value], cancellationToken)
            ? Result.Success
            : DomainErrors.ServiceCategory.NotFound;
}

public sealed class CreateTaskDraftValidator : AbstractValidator<CreateTaskDraft>
{
    public CreateTaskDraftValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        Include(new TaskDraftInputValidator());
    }
}

public sealed class UpdateTaskDraftValidator : AbstractValidator<UpdateTaskDraft>
{
    public UpdateTaskDraftValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        RuleFor(x => x.TaskId).NotEmpty();
        Include(new TaskDraftInputValidator());
    }
}

public sealed class PublishTaskValidator : AbstractValidator<PublishTask>
{
    public PublishTaskValidator()
    {
        RuleFor(x => x.CustomerAccountId).NotEmpty();
        RuleFor(x => x.TaskId).NotEmpty();
    }
}

public sealed class CreateTaskDraftHandler(
    ITaskRepository tasks,
    IServiceCategoryLookup categories,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<CreateTaskDraft, ErrorOr<CreateTaskDraftResult>>
{
    public async ValueTask<ErrorOr<CreateTaskDraftResult>> Handle(CreateTaskDraft command, CancellationToken cancellationToken)
    {
        var category = await TaskDraftRules.EnsureCategoryExists(categories, command.CategoryId, cancellationToken);
        if (category.IsError)
        {
            return category.Errors;
        }

        var details = ((ITaskDraftInput)command).ToDetails();
        var created = TaskItem.CreateDraft(command.CustomerAccountId, details, clock.UtcNow);
        if (created.IsError)
        {
            return created.Errors;
        }

        tasks.Add(created.Value);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new CreateTaskDraftResult(created.Value.Id);
    }
}

public sealed class UpdateTaskDraftHandler(
    ITaskRepository tasks,
    IServiceCategoryLookup categories,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<UpdateTaskDraft, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(UpdateTaskDraft command, CancellationToken cancellationToken)
    {
        var task = await tasks.GetByIdAsync(command.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        if (task.CustomerAccountId != command.CustomerAccountId)
        {
            return DomainErrors.Task.NotOwner;
        }

        var category = await TaskDraftRules.EnsureCategoryExists(categories, command.CategoryId, cancellationToken);
        if (category.IsError)
        {
            return category.Errors;
        }

        var details = ((ITaskDraftInput)command).ToDetails();
        var result = task.UpdateDraft(details, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}

public sealed class PublishTaskHandler(
    ITaskRepository tasks,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOptions<MarketplaceOptions> options) : ICommandHandler<PublishTask, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(PublishTask command, CancellationToken cancellationToken)
    {
        var task = await tasks.GetByIdAsync(command.TaskId, cancellationToken);
        if (task is null)
        {
            return DomainErrors.Task.NotFound;
        }

        if (task.CustomerAccountId != command.CustomerAccountId)
        {
            return DomainErrors.Task.NotOwner;
        }

        var result = task.Publish(options.Value.BiddingWindow, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}
