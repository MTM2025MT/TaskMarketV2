namespace TaskMarket.Application.Common.Abstractions;

public sealed record EmailMessage(string To, string Subject, string HtmlBody, string TextBody);

/// <summary>Sends email. Implemented with MailKit in Infrastructure.</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
