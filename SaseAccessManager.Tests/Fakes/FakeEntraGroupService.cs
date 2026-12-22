using SaseAccessManager.Services;

namespace SaseAccessManager.Tests.Fakes;

public class FakeEntraGroupService : IEntraGroupService
{
    public bool Enabled { get; set; } = true;
    public EntraGroupResult AoAdicionar { get; set; } = new(EntraGroupStatus.Ok);
    public EntraGroupResult AoRemover { get; set; } = new(EntraGroupStatus.Ok);
    public HashSet<string> Inexistentes { get; } = [];
    public HashSet<string> IdsComErro { get; } = [];

    public Task<EntraGroupResult> AdicionarAsync(string emailSam, string origem, CancellationToken ct = default) => Task.FromResult(AoAdicionar);
    public Task<EntraGroupResult> RemoverAsync(string emailSam, string origem, CancellationToken ct = default) => Task.FromResult(AoRemover);
    public Task<string?> ObterUserIdAsync(string upn, CancellationToken ct = default) =>
        Task.FromResult(Inexistentes.Contains(upn) ? null : "id-" + upn);
    public Task<List<EntraGroupMember>> ListarMembrosAsync(CancellationToken ct = default) => Task.FromResult(new List<EntraGroupMember>());
    public Task AdicionarPorIdAsync(string userId, CancellationToken ct = default) => Aplicar(userId);
    public Task RemoverPorIdAsync(string userId, CancellationToken ct = default) => Aplicar(userId);

    private Task Aplicar(string id) =>
        IdsComErro.Contains(id) ? throw new InvalidOperationException("HTTP 403") : Task.CompletedTask;
}
