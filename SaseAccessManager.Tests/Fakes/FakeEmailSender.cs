using SaseAccessManager.Notifications.Email;

namespace SaseAccessManager.Tests.Fakes;

public class FakeEmailSender : IEmailSender
{
    public List<EmailMessage> Sent { get; } = new();
    public HashSet<string> FailFor { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (message.To.Any(FailFor.Contains))
            throw new HttpRequestException("Falha simulada no Graph");

        Sent.Add(message);
        return Task.CompletedTask;
    }

    public List<EmailMessage> To(string address) =>
        Sent.Where(m => m.To.Contains(address, StringComparer.OrdinalIgnoreCase)).ToList();
}
