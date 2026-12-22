using SaseAccessManager.Services;

namespace SaseAccessManager.Tests.Fakes;

public class FakeAuditor : IAuditor
{
    public List<AuditoriaEvento> Eventos { get; } = [];

    public Task RegistrarAsync(AuditoriaEvento e)
    {
        Eventos.Add(e);
        return Task.CompletedTask;
    }
}
