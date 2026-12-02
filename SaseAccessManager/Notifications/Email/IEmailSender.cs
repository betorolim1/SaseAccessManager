namespace SaseAccessManager.Notifications.Email
{
    public record EmailMessage(IReadOnlyList<string> To, string Subject, string HtmlBody);

    public interface IEmailSender
    {
        /// <summary>Envia o e-mail; lança exceção se falhar.</summary>
        Task SendAsync(EmailMessage message, CancellationToken ct);
    }
}
