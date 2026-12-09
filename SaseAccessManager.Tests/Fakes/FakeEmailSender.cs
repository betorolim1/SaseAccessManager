using SaseAccessManager.Notifications.Email;

namespace SaseAccessManager.Tests.Fakes;

public class FakeEmailSender : IEmailSender
{
    public List<EmailMessage> Sent { get; } = new();
    public HashSet<string> FailFor { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Simula timeout do HttpClient (TaskCanceledException sem cancelamento pedido).</summary>
    public HashSet<string> TimeoutFor { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (message.To.Any(TimeoutFor.Contains))
            throw new TaskCanceledException("Timeout simulado do HttpClient");

        if (message.To.Any(FailFor.Contains))
            throw new HttpRequestException("Falha simulada no Graph");

        Sent.Add(message);
        return Task.CompletedTask;
    }

    public List<EmailMessage> To(string address) =>
        Sent.Where(m => m.To.Contains(address, StringComparer.OrdinalIgnoreCase)).ToList();
}
