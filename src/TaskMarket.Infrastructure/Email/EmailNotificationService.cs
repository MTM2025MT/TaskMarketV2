using System.Net;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Infrastructure.Persistence;

namespace TaskMarket.Infrastructure.Email;

/// <summary>INotificationService over email (D-046). Plain notices; links come with the frontend.</summary>
internal sealed class EmailNotificationService(AppDbContext dbContext, IEmailSender emailSender) : INotificationService
{
    public async Task NotifyTaskMatchedAsync(
        Guid taskId, IReadOnlyList<Guid> contractorProfileIds, CancellationToken cancellationToken)
    {
        var title = await TaskTitleAsync(taskId, cancellationToken);
        var recipients = await (
            from p in dbContext.ContractorProfiles.AsNoTracking()
            join a in dbContext.UserAccounts.AsNoTracking() on p.UserAccountId equals a.Id
            where contractorProfileIds.Contains(p.Id)
            select new { a.Email, p.DisplayName }).ToListAsync(cancellationToken);

        foreach (var recipient in recipients)
        {
            await SendAsync(recipient.Email, "A new task matches your skills",
                $"Hello {recipient.DisplayName}, a new task \"{title}\" in your city matches your skills and is open for bidding.",
                cancellationToken);
        }
    }

    public async Task NotifyDirectOfferReceivedAsync(
        Guid directOfferId, Guid taskId, Guid contractorAccountId, CancellationToken cancellationToken)
    {
        var title = await TaskTitleAsync(taskId, cancellationToken);
        var email = await EmailOfAsync(contractorAccountId, cancellationToken);
        if (email is not null)
        {
            await SendAsync(email, "You received a direct offer",
                $"A customer sent you a direct offer for the task \"{title}\". Accept, decline or counter it before it expires.",
                cancellationToken);
        }
    }

    public async Task NotifyTaskCancelledAsync(
        Guid taskId, IReadOnlyList<Guid> contractorAccountIds, CancellationToken cancellationToken)
    {
        var title = await TaskTitleAsync(taskId, cancellationToken);
        var emails = await dbContext.UserAccounts.AsNoTracking()
            .Where(a => contractorAccountIds.Contains(a.Id))
            .Select(a => a.Email)
            .ToListAsync(cancellationToken);

        foreach (var email in emails)
        {
            await SendAsync(email, "A task was cancelled",
                $"The customer cancelled the task \"{title}\", so your open offer or bid on it has been closed.",
                cancellationToken);
        }
    }

    public async Task NotifyContractorHiredAsync(
        Guid jobContractId, Guid taskId, Guid customerAccountId, Guid contractorAccountId, CancellationToken cancellationToken)
    {
        var title = await TaskTitleAsync(taskId, cancellationToken);
        var customerEmail = await EmailOfAsync(customerAccountId, cancellationToken);
        var contractorEmail = await EmailOfAsync(contractorAccountId, cancellationToken);

        if (customerEmail is not null)
        {
            await SendAsync(customerEmail, "Contractor hired",
                $"You hired a contractor for \"{title}\". Please pay into escrow to confirm the job.", cancellationToken);
        }

        if (contractorEmail is not null)
        {
            await SendAsync(contractorEmail, "You were hired",
                $"You were hired for \"{title}\". The customer will now pay into escrow.", cancellationToken);
        }
    }

    private async Task<string> TaskTitleAsync(Guid taskId, CancellationToken cancellationToken) =>
        await dbContext.Tasks.AsNoTracking().Where(t => t.Id == taskId).Select(t => t.Title).FirstOrDefaultAsync(cancellationToken)
        ?? "your task";

    private Task<string?> EmailOfAsync(Guid accountId, CancellationToken cancellationToken) =>
        dbContext.UserAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => (string?)a.Email)
            .FirstOrDefaultAsync(cancellationToken);

    private Task SendAsync(string to, string subject, string text, CancellationToken cancellationToken) =>
        emailSender.SendAsync(
            new EmailMessage(to, $"TaskMarket: {subject}", $"<p>{WebUtility.HtmlEncode(text)}</p>", text), cancellationToken);
}
