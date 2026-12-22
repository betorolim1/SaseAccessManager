using Microsoft.Extensions.Options;
using SaseAccessManager.Models;
using SaseAccessManager.Options;

namespace SaseAccessManager.Services
{
    /// <summary>Quem precisa entrar no grupo: UPN e o e-mail do SAM que o originou.</summary>
    public record EntraGroupAdd(string Upn, string Email);

    /// <summary>
    /// Diferença entre o desejado (ativos no SAM + whitelist) e os membros atuais do grupo.
    /// Bloqueio preenchido = remoções acima da trava; nesse caso nenhuma remoção é feita na rodada.
    /// </summary>
    public record EntraGroupPlan(
        List<EntraGroupAdd> ToAdd,
        List<EntraGroupMember> ToRemove,
        int Desejados,
        int Membros,
        string? Bloqueio)
    {
        public bool RemocoesBloqueadas => Bloqueio is not null;
    }

    public record EntraGroupApplyResult(
        int Adicionados, int Removidos, int NaoEncontrados, int Erros, List<string> Falhas, bool RemocoesBloqueadas, bool DryRun);

    /// <summary>
    /// Reconciliação do grupo "Allow Sase VPN" com o SAM, usada pelo SyncWorker e pelo botão Sincronizar.
    /// </summary>
    public class EntraGroupReconciler
    {
        private readonly IEntraGroupService _group;
        private readonly IOptionsMonitor<EntraGroupOptions> _options;
        private readonly IAuditor _auditor;
        private readonly ILogger<EntraGroupReconciler> _logger;

        public EntraGroupReconciler(
            IEntraGroupService group, IOptionsMonitor<EntraGroupOptions> options, IAuditor auditor,
            ILogger<EntraGroupReconciler> logger)
        {
            _group = group;
            _options = options;
            _auditor = auditor;
            _logger = logger;
        }

        public bool Enabled => _group.Enabled;
        public bool DryRun => _options.CurrentValue.DryRun;

        /// <summary>Lê os membros do grupo e calcula o plano.</summary>
        public async Task<EntraGroupPlan> CalcularAsync(List<TemporarySaseUser> localUsers, CancellationToken ct = default)
        {
            var membros = await _group.ListarMembrosAsync(ct);
            var o = _options.CurrentValue;
            return Planejar(localUsers, SaseSyncService.WhitelistEmails, membros, o.MaxRemocoes, o.MaxRemocoesPercentual);
        }

        /// <summary>
        /// Regra pura da reconciliação. Desejado = UPNs de todos os ativos no SAM (Admins incluídos) e da whitelist,
        /// deduplicados por UPN; externos ficam de fora.
        /// </summary>
        public static EntraGroupPlan Planejar(
            IEnumerable<TemporarySaseUser> localUsers,
            IEnumerable<string> whitelist,
            IReadOnlyCollection<EntraGroupMember> membros,
            int maxRemocoes,
            int maxPercentual)
        {
            var ativos = localUsers.Where(u => u.ST_USUARIO == UserStatus.Active).ToList();

            // Proteção: banco sem ativos faria o grupo inteiro parecer sobra
            if (ativos.Count == 0)
                throw new InvalidOperationException(
                    "O banco do SAM não tem usuários ativos. Reconciliação do grupo cancelada por segurança.");

            var desejados = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var email in ativos.Select(u => u.DS_EMAIL).Concat(whitelist))
            {
                var upn = EntraGroupService.MapearParaUpn(email);
                if (upn is not null)
                    desejados.TryAdd(upn, email);
            }

            var upnsMembros = membros.Select(m => m.Upn).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var toAdd = desejados
                .Where(d => !upnsMembros.Contains(d.Key))
                .Select(d => new EntraGroupAdd(d.Key, d.Value))
                .OrderBy(a => a.Upn, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var toRemove = membros
                .Where(m => !desejados.ContainsKey(m.Upn))
                .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(m => m.Upn, StringComparer.OrdinalIgnoreCase)
                .ToList();

            string? bloqueio = null;
            var acimaDoPercentual = membros.Count > 0 && toRemove.Count * 100 > membros.Count * maxPercentual;

            if (toRemove.Count > maxRemocoes || acimaDoPercentual)
            {
                bloqueio = $"{toRemove.Count} remoção(ões) calculada(s) para {membros.Count} membro(s) " +
                           $"(limite: {maxRemocoes} ou {maxPercentual}% do grupo).";
            }

            return new EntraGroupPlan(toAdd, toRemove, desejados.Count, membros.Count, bloqueio);
        }

        /// <summary>Aplica o plano. Em DryRun só loga; com a trava acionada, faz só as adições.</summary>
        public async Task<EntraGroupApplyResult> AplicarAsync(EntraGroupPlan plan, string origem, CancellationToken ct = default)
        {
            var dryRun = DryRun;
            var prefixo = dryRun ? "[DRY-RUN] " : "";
            int adicionados = 0, removidos = 0, naoEncontrados = 0;
            var falhas = new List<string>();

            _logger.LogInformation(
                "{Prefixo}Grupo Entra ({Origem}): {Membros} membro(s), {Desejados} desejado(s); {Add} a adicionar, {Rem} a remover.",
                prefixo, origem, plan.Membros, plan.Desejados, plan.ToAdd.Count, plan.ToRemove.Count);

            foreach (var add in plan.ToAdd)
            {
                try
                {
                    var userId = await _group.ObterUserIdAsync(add.Upn, ct);
                    if (userId is null)
                    {
                        naoEncontrados++;
                        _logger.LogWarning("Grupo Entra: UPN {Upn} (SAM: {Email}) não existe no Entra; não adicionado ({Origem}).",
                            add.Upn, add.Email, origem);
                        continue;
                    }

                    if (!dryRun)
                        await _group.AdicionarPorIdAsync(userId, ct);

                    adicionados++;
                    _logger.LogInformation("{Prefixo}Grupo Entra: {Email} (UPN {Upn}) {Acao} ao grupo ({Origem}).",
                        prefixo, add.Email, add.Upn, dryRun ? "seria adicionado" : "adicionado", origem);

                    if (!dryRun)
                        await Auditar(AuditoriaAcao.EntradaGrupoEntra, add.Email, true, $"Login Microsoft: {add.Upn}");
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    falhas.Add($"{add.Upn}: {ex.Message}");
                    _logger.LogError("Grupo Entra: falha ao adicionar {Email} (UPN {Upn}) ({Origem}): {Erro}",
                        add.Email, add.Upn, origem, ex.Message);
                    if (!dryRun)
                        await Auditar(AuditoriaAcao.EntradaGrupoEntra, add.Email, false, $"Login Microsoft: {add.Upn}; Erro: {ex.Message}");
                }
            }

            if (plan.RemocoesBloqueadas)
            {
                _logger.LogCritical(
                    "Grupo Entra ({Origem}): remoções ABORTADAS pela trava de segurança: {Bloqueio} Nenhum membro foi removido. Primeiros: {Upns}",
                    origem, plan.Bloqueio, string.Join(", ", plan.ToRemove.Take(10).Select(m => m.Upn)));
            }
            else
            {
                foreach (var membro in plan.ToRemove)
                {
                    try
                    {
                        if (!dryRun)
                            await _group.RemoverPorIdAsync(membro.Id, ct);

                        removidos++;
                        _logger.LogInformation("{Prefixo}Grupo Entra: {Upn} {Acao} do grupo ({Origem}).",
                            prefixo, membro.Upn, dryRun ? "seria removido" : "removido", origem);

                        if (!dryRun)
                            await Auditar(AuditoriaAcao.SaidaGrupoEntra, membro.Upn, true, "Sem cadastro ativo no SAM");
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        falhas.Add($"{membro.Upn}: {ex.Message}");
                        _logger.LogError("Grupo Entra: falha ao remover {Upn} ({Origem}): {Erro}", membro.Upn, origem, ex.Message);
                        if (!dryRun)
                            await Auditar(AuditoriaAcao.SaidaGrupoEntra, membro.Upn, false, $"Erro: {ex.Message}");
                    }
                }
            }

            _logger.LogInformation(
                "{Prefixo}Grupo Entra ({Origem}) concluído. Adicionados: {Add}, Removidos: {Rem}, Não encontrados no Entra: {NaoEnc}, Erros: {Erros}.",
                prefixo, origem, adicionados, removidos, naoEncontrados, falhas.Count);

            return new EntraGroupApplyResult(adicionados, removidos, naoEncontrados, falhas.Count, falhas, plan.RemocoesBloqueadas, dryRun);
        }

        private Task Auditar(string acao, string email, bool sucesso, string detalhe) =>
            _auditor.RegistrarAsync(new AuditoriaEvento(acao, email, null, sucesso, detalhe, AuditoriaOrigem.Sincronizacao));
    }
}
