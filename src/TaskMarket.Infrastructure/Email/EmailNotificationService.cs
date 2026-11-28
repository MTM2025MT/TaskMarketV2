using System.Net;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Common.Security;
using TaskMarket.Domain.Execution;
using TaskMarket.Infrastructure.Persistence;

namespace TaskMarket.Infrastructure.Email;

/// <summary>INotificationService over email (D-046). Plain notices; links come with the frontend.</summary>
internal sealed class EmailNotificationService(AppDbContext dbContext, IEmailSender emailSender, IClock clock)
    : INotificationService
{
    private const int MaxProblemsPerAlert = 100;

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

    public async Task NotifyEscrowFundedAsync(Guid jobContractId, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(contract.CustomerAccountId, "Payment received",
            $"Your payment for \"{title}\" is now held in escrow.", cancellationToken);
        await SendIfKnownAsync(contract.ContractorAccountId, "The job is funded",
            $"The customer's payment for \"{title}\" is now held in escrow.", cancellationToken);
    }

    public async Task NotifyEscrowFundingFailedAsync(Guid jobContractId, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null || contract.Status != JobContractStatus.AwaitingPayment || clock.UtcNow >= contract.PaymentDueAtUtc)
        {
            return; // the customer cannot pay again; the cancellation email tells them instead (D-086)
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(contract.CustomerAccountId, "Your payment did not go through",
            $"We could not take your payment for \"{title}\". Please pay again before the payment window ends, or the hire will be cancelled.",
            cancellationToken);
    }

    public async Task NotifyEscrowRefundedAsync(Guid jobContractId, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(contract.CustomerAccountId, "Your payment was refunded",
            contract.Status == JobContractStatus.HireCancelled
                ? $"Your payment for \"{title}\" was confirmed after the hire had been cancelled, so it has been refunded to you in full."
                : $"Your payment for \"{title}\" has been refunded to you in full.",
            cancellationToken);
    }

    public async Task NotifyAdminsOfPaymentProblemsAsync(IReadOnlyList<PaymentProblem> problems, CancellationToken cancellationToken)
    {
        if (problems.Count == 0)
        {
            return;
        }

        var adminEmails = await AdminEmailsAsync(cancellationToken);

        var shown = problems.Take(MaxProblemsPerAlert)
            .Select(p => $"- {p.Kind}: contract {p.JobContractId}, escrow payment {p.EscrowPaymentId?.ToString() ?? "none"}. {p.Detail}");
        var more = problems.Count > MaxProblemsPerAlert ? $"\n... and {problems.Count - MaxProblemsPerAlert} more (see the logs)." : string.Empty;
        var text = $"{problems.Count} payment(s) need an Admin:\n{string.Join('\n', shown)}{more}";

        foreach (var email in adminEmails)
        {
            await emailSender.SendAsync(
                new EmailMessage(email, "TaskMarket: Payment needs attention",
                    $"<pre>{WebUtility.HtmlEncode(text)}</pre>", text),
                cancellationToken);
        }
    }

    public async Task NotifyHireCancelledAsync(
        Guid taskId, Guid customerAccountId, Guid contractorAccountId, bool paymentUnconfirmed, CancellationToken cancellationToken)
    {
        var title = await TaskTitleAsync(taskId, cancellationToken);
        if (paymentUnconfirmed)
        {
            await SendIfKnownAsync(customerAccountId, "Your job will not happen",
                $"We could not confirm your payment for \"{title}\" with the payment provider in time, so the job will not happen and the hire was cancelled. "
                + "The task is back in your drafts. If the payment is confirmed later, it will be refunded to you automatically.",
                cancellationToken);
            await SendIfKnownAsync(contractorAccountId, "A job will not happen",
                $"The customer's payment for \"{title}\" could not be confirmed in time, so the job will not happen and the hire was cancelled.",
                cancellationToken);
            return;
        }

        await SendIfKnownAsync(customerAccountId, "Your hire was cancelled",
            $"The payment for \"{title}\" was not completed in time, so the hire was cancelled and the task is back in your drafts.",
            cancellationToken);
        await SendIfKnownAsync(contractorAccountId, "A hire was cancelled",
            $"The customer did not complete the payment for \"{title}\" in time, so the hire was cancelled.", cancellationToken);
    }

    public async Task NotifyWorkStartedAsync(Guid jobContractId, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(contract.CustomerAccountId, "Work started",
            $"The contractor has started the work on \"{title}\".", cancellationToken);
    }

    public async Task NotifyWorkCompletedAsync(Guid jobContractId, DateTime autoApproveAtUtc, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(contract.CustomerAccountId, "Work completed, please check it",
            $"The contractor has completed the work on \"{title}\". Please approve it or ask for a revision. If you do nothing, "
            + $"the work is approved automatically on {autoApproveAtUtc:yyyy-MM-dd HH:mm} UTC and the contractor is paid.",
            cancellationToken);
    }

    public async Task NotifyRevisionRequestedAsync(Guid jobContractId, int revisionCount, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(contract.ContractorAccountId, "Revision requested",
            $"The customer asked for a revision of the work on \"{title}\" (revision {revisionCount}). See the chat for details "
            + "and complete the work again when it is done.", cancellationToken);
    }

    public async Task NotifyWorkApprovedAsync(Guid jobContractId, bool automatically, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(contract.ContractorAccountId, "Work approved",
            automatically
                ? $"Your work on \"{title}\" was approved automatically because the customer did not respond in time. The payment is on its way."
                : $"The customer approved your work on \"{title}\". The payment is on its way.",
            cancellationToken);
    }

    public async Task NotifyContractorPaidOutAsync(Guid payoutId, CancellationToken cancellationToken)
    {
        var payout = await dbContext.Payouts.AsNoTracking()
            .Where(p => p.Id == payoutId)
            .Select(p => new { p.JobContractId, p.ContractorAccountId, p.NetAmount, p.PlatformFee, p.FineDeducted })
            .FirstOrDefaultAsync(cancellationToken);
        var contract = payout is null ? null : await ContractPartiesAsync(payout.JobContractId, cancellationToken);
        if (payout is null || contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(payout.ContractorAccountId, "You have been paid",
            payout.FineDeducted > 0
                ? $"We sent you {payout.NetAmount:0.00} for \"{title}\" (platform fee {payout.PlatformFee:0.00}, open fines taken "
                  + $"{payout.FineDeducted:0.00})."
                : $"We sent you {payout.NetAmount:0.00} for \"{title}\" (platform fee {payout.PlatformFee:0.00}).", cancellationToken);
    }

    public async Task NotifyContractNoticeAsync(Guid jobContractId, ContractNotice notice, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        var deadline = await dbContext.JobContracts.AsNoTracking().Where(c => c.Id == jobContractId)
            .Select(c => c.DisputeWindowEndsAtUtc).FirstOrDefaultAsync(cancellationToken);
        var (customerSubject, customerText, contractorSubject, contractorText) = notice switch
        {
            ContractNotice.WorkRejected => (
                (string?)null,
                (string?)null,
                "Your work was rejected",
                $"The customer rejected your work on \"{title}\". If you do not agree, raise a dispute before "
                + $"{deadline:yyyy-MM-dd HH:mm} UTC; otherwise the customer is refunded in full."),
            ContractNotice.DisputeResolvedForContractor => (
                "The dispute was decided",
                $"Our team decided the dispute about \"{title}\" for the contractor. The payment is released to the contractor.",
                "The dispute was decided for you",
                $"Our team decided the dispute about \"{title}\" for you. The payment is on its way."),
            ContractNotice.DisputeResolvedForCustomer => (
                "The dispute was decided for you",
                $"Our team decided the dispute about \"{title}\" for you. Your payment is refunded in full. The task is closed; "
                + "you can repost it.",
                "The dispute was decided",
                $"Our team decided the dispute about \"{title}\" for the customer, who gets a full refund. This counts as a penalty."),
            ContractNotice.DisputeResolvedWithSplit => (
                "The dispute was decided",
                $"Our team split the payment for \"{title}\": your part is refunded to you. The task is closed; you can repost it.",
                "The dispute was decided",
                $"Our team split the payment for \"{title}\": your part is paid out to you."),
            ContractNotice.CancelledForSuspension => (
                "Your job was cancelled",
                $"The contractor of \"{title}\" can no longer take the job, so it was cancelled. Your payment is refunded in full "
                + "and the task is back in your drafts: you can publish it again.",
                "A job was cancelled",
                $"Because your account is suspended, \"{title}\" was cancelled and the customer is refunded in full."),
            ContractNotice.CancelledByCustomer => (
                "Your job was cancelled",
                $"You cancelled \"{title}\". Your payment is returned to you; if you cancelled late, the cancellation fee is kept "
                + "for the contractor.",
                "A job was cancelled",
                $"The customer cancelled \"{title}\". If they cancelled late, you receive the cancellation fee."),
            ContractNotice.CancelledByContractor => (
                "Your contractor withdrew",
                $"The contractor withdrew from \"{title}\". Your payment is refunded in full. The task is closed; you can repost it.",
                "You withdrew from a job",
                $"You withdrew from \"{title}\". The customer gets a full refund."),
            _ => (
                "Your contractor did not show up",
                $"The contractor did not start \"{title}\" in time. Your payment is refunded in full and you receive a discount "
                + "credit. The task is closed; you can repost it.",
                "You were marked as a no-show",
                $"You did not start \"{title}\" in time, so it was marked as a no-show and the customer gets a full refund."),
        };

        if (customerSubject is not null)
        {
            await SendIfKnownAsync(contract.CustomerAccountId, customerSubject, customerText!, cancellationToken);
        }

        await SendIfKnownAsync(contract.ContractorAccountId, contractorSubject, contractorText, cancellationToken);
    }

    public async Task NotifyDisputeRaisedAsync(
        Guid disputeTicketId, Guid jobContractId, bool raisedByCustomer, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(raisedByCustomer ? contract.ContractorAccountId : contract.CustomerAccountId, "A dispute was raised",
            $"The {(raisedByCustomer ? "customer" : "contractor")} raised a dispute about \"{title}\". The payment is held until our "
            + "team decides. You can add your side (text and links) to the dispute.", cancellationToken);

        var admins = await AdminEmailsAsync(cancellationToken);
        foreach (var admin in admins)
        {
            await SendAsync(admin, "A dispute needs a decision",
                $"Dispute {disputeTicketId} about contract {jobContractId} (\"{title}\") was raised by the "
                + $"{(raisedByCustomer ? "customer" : "contractor")}. Read the evidence and the chat, then resolve it.",
                cancellationToken);
        }
    }

    public Task NotifyContractorPenalizedAsync(
        Guid contractorAccountId, string level, int penaltyCount, decimal fineAmount, CancellationToken cancellationToken) =>
        level switch
        {
            "Warning" => SendIfKnownAsync(contractorAccountId, "You received a warning",
                $"You received a warning (penalty {penaltyCount}). Further penalties lead to fines and a suspension.", cancellationToken),
            "Fine" => SendIfKnownAsync(contractorAccountId, "You received a fine",
                $"You received a fine of {fineAmount:0.00} (penalty {penaltyCount}). It is taken from your next payouts.",
                cancellationToken),
            _ => SendIfKnownAsync(contractorAccountId, "Your account is suspended",
                $"Your account is suspended (penalty {penaltyCount}). You cannot take new work. Started jobs and jobs scheduled soon "
                + "stay with you; your other jobs are cancelled and their customers refunded.", cancellationToken),
        };

    public Task NotifyContractorSuspensionLiftedAsync(Guid contractorAccountId, CancellationToken cancellationToken) =>
        SendIfKnownAsync(contractorAccountId, "Your suspension was lifted",
            "Our team lifted your suspension. You can take new work again.", cancellationToken);

    public async Task NotifyStartWorkReminderAsync(Guid jobContractId, DateTime noShowAtUtc, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(contract.ContractorAccountId, "Please start the work",
            $"\"{title}\" is scheduled now. Press Start work when you begin. If the work has not started by "
            + $"{noShowAtUtc:yyyy-MM-dd HH:mm} UTC, it is marked as a no-show.", cancellationToken);
    }

    public async Task NotifyEscrowPartiallyRefundedAsync(
        Guid jobContractId, decimal refundedAmount, decimal fee, CancellationToken cancellationToken)
    {
        var contract = await ContractPartiesAsync(jobContractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        var title = await TaskTitleAsync(contract.TaskId, cancellationToken);
        await SendIfKnownAsync(contract.CustomerAccountId, "Your payment was partly refunded",
            $"We returned {refundedAmount:0.00} for \"{title}\". The late cancellation fee of {fee:0.00} went to the contractor.",
            cancellationToken);
    }

    public Task NotifyDiscountCreditIssuedAsync(
        Guid customerAccountId, decimal amount, decimal balance, CancellationToken cancellationToken) =>
        SendIfKnownAsync(customerAccountId, "You received a discount credit",
            $"We are sorry the contractor did not show up. You received a discount credit of {amount:0.00}; your balance is "
            + $"{balance:0.00}.", cancellationToken);

    private async Task<List<string>> AdminEmailsAsync(CancellationToken cancellationToken) =>
        await (
            from userRole in dbContext.UserRoles.AsNoTracking()
            join role in dbContext.Roles.AsNoTracking() on userRole.RoleId equals role.Id
            join user in dbContext.Users.AsNoTracking() on userRole.UserId equals user.Id
            where role.Name == Roles.Admin && user.Email != null
            select user.Email!).Distinct().ToListAsync(cancellationToken);

    private Task<ContractParties?> ContractPartiesAsync(Guid jobContractId, CancellationToken cancellationToken) =>
        dbContext.JobContracts.AsNoTracking()
            .Where(c => c.Id == jobContractId)
            .Select(c => new ContractParties(c.TaskId, c.CustomerAccountId, c.ContractorAccountId, c.Status, c.PaymentDueAtUtc))
            .FirstOrDefaultAsync(cancellationToken);

    private async Task SendIfKnownAsync(Guid accountId, string subject, string text, CancellationToken cancellationToken)
    {
        var email = await EmailOfAsync(accountId, cancellationToken);
        if (email is not null)
        {
            await SendAsync(email, subject, text, cancellationToken);
        }
    }

    private sealed record ContractParties(
        Guid TaskId, Guid CustomerAccountId, Guid ContractorAccountId, JobContractStatus Status, DateTime PaymentDueAtUtc);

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
