using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SaseAccessManager.Cache;
using SaseAccessManager.DTOs;
using Microsoft.Extensions.Options;
using SaseAccessManager.Helper;
using SaseAccessManager.Models;
using SaseAccessManager.Options;
using SaseAccessManager.Services;

namespace SaseAccessManager.Pages.Users;

#if !DEBUG
[Authorize]
#endif
public class IndexModel : PageModel
{
    private readonly PostgresUserStore _store;
    private readonly UserService _service;
    private readonly ISaseGroupCache _groupCache;
    private readonly SaseSyncService _sync;
    private readonly IAvisoStore _avisos;
    private readonly ILogger<IndexModel> _logger;

    [TempData]
    public string? ErrorMessage { get; set; }

    [TempData]
    public string? ToastMessage { get; set; }

    [TempData]
    public string? ToastType { get; set; }

    public List<TemporarySaseUser> Users { get; set; } = new();
    public IReadOnlyList<SaseGroupDto> AllGroups { get; private set; } = [];

    /// <summary>Último ciclo de aviso de expiração por usuário (tooltip da coluna Expira em).</summary>
    public Dictionary<Guid, CycleSummary> Ciclos { get; private set; } = new();


    /// <summary>Dias sem uso a partir dos quais o usuário entra no filtro "Sem uso" (UltimoUso:DiasInatividade).</summary>
    public int DiasInatividade { get; }

    /// <summary>Aviso do vencimento do segredo do SAM-Graph (null = nada a avisar).</summary>
    public string? AvisoSegredoEntra { get; private set; }

    private readonly EntraGroupReconciler _grupo;
    private readonly EntraGroupOptions _grupoOptions;

    public IndexModel(
        PostgresUserStore store, UserService service, ISaseGroupCache groupCache,
        SaseSyncService sync, IAvisoStore avisos, ILogger<IndexModel> logger,
        EntraGroupReconciler grupo, IOptionsSnapshot<EntraGroupOptions> grupoOptions,
        IOptionsSnapshot<UltimoUsoOptions> ultimoUsoOptions)
    {
        DiasInatividade = ultimoUsoOptions.Value.DiasInatividade;
        _store = store;
        _service = service;
        _groupCache = groupCache;
        _sync = sync;
        _avisos = avisos;
        _logger = logger;
        _grupo = grupo;
        _grupoOptions = grupoOptions.Value;
    }

    /// <summary>Texto do banner quando faltam menos de 30 dias para o segredo do SAM-Graph vencer.</summary>
    public static string? MontarAvisoSegredo(EntraGroupOptions o, DateOnly hojeBrasilia)
    {
        if (!o.Enabled || o.SecretExpiresOn is not { } vence)
            return null;

        var dias = DateOnly.FromDateTime(vence).DayNumber - hojeBrasilia.DayNumber;
        if (dias >= EntraGroupOptions.DiasAvisoSegredo)
            return null;

        var quando = dias switch
        {
            < 0 => $"venceu em {vence:dd/MM/yyyy}",
            0 => "vence hoje",
            1 => $"vence amanhã ({vence:dd/MM/yyyy})",
            _ => $"vence em {dias} dias ({vence:dd/MM/yyyy})"
        };

        return $"O segredo do app SAM-Graph (grupo Allow Sase VPN) {quando}. " +
               "Gere um novo no Entra ID e atualize a variável EntraGroup__ClientSecret e o EntraGroup:SecretExpiresOn.";
    }

    /// <summary>
    /// GET /Users?handler=Orphans — lista os órfãos (no SASE, mas não ativos no SAM) para o modal de sincronização.
    /// </summary>
    public async Task<IActionResult> OnGetOrphans(CancellationToken ct)
    {
        try
        {
            var report = await _sync.FindOrphansAsync(ct);

            return new JsonResult(new
            {
                orphans = report.ToRemove
                    .OrderBy(o => o.Email, StringComparer.OrdinalIgnoreCase)
                    .Select(o => new { id = o.Id, email = o.Email }),
                admins = report.Admins.Count,
                whitelisted = report.Whitelisted.Count,
                saseTotal = report.SaseCount,
                grupo = await PreviaGrupoEntra(ct)
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro ao buscar usuários órfãos para sincronização manual.");

            // Mensagem amigável; o detalhe técnico fica no log
            var msg = ex is InvalidOperationException
                ? ex.Message
                : "Não foi possível consultar o SASE agora. Veja os logs para detalhes.";

            // A prévia do grupo do Entra não depende do SASE: continua aparecendo mesmo com a falha dos órfãos
            var grupo = await PreviaGrupoEntra(ct);
            if (grupo is not null)
                return new JsonResult(new { error = msg, grupo });

            return new JsonResult(new { error = msg }) { StatusCode = 500 };
        }
    }

    /// <summary>
    /// Confirmação da sincronização manual. Os órfãos são recalculados aqui:
    /// só é removido quem estava na lista mostrada E continua órfão agora.
    /// </summary>
    public async Task<IActionResult> OnPostSyncOrphans(List<string>? ids, bool aplicarGrupo = false)
    {
        var quem = User.Identity?.Name ?? "usuário desconhecido";
        var selecionados = (ids ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        aplicarGrupo = aplicarGrupo && _grupo.Enabled;

        if (selecionados.Count == 0 && !aplicarGrupo)
        {
            ToastMessage = "Nenhum usuário selecionado para remoção.";
            ToastType = "error";
            return RedirectToPage();
        }

        // Órfãos e grupo são independentes: o resultado de cada um vira uma parte do aviso
        var partes = new List<string>();
        var houveErro = false;

        if (selecionados.Count > 0)
            houveErro |= await RemoverOrfaosSelecionados(selecionados, quem, partes);

        if (aplicarGrupo)
            houveErro |= await ReconciliarGrupoManual(quem, partes);

        ToastMessage = string.Join("\n", partes);
        ToastType = houveErro ? "error" : "success";

        return RedirectToPage();
    }

    /// <summary>Prévia do grupo do Entra para o modal; null com a integração desligada.</summary>
    private async Task<object?> PreviaGrupoEntra(CancellationToken ct)
    {
        if (!_grupo.Enabled)
            return null;

        try
        {
            var plan = await _grupo.CalcularAsync(await _store.GetAll(), ct);

            return new
            {
                adicionar = plan.ToAdd.Select(a => a.Upn),
                remover = plan.ToRemove.Select(m => m.Upn),
                membros = plan.Membros,
                bloqueio = plan.Bloqueio,
                dryRun = _grupo.DryRun
            };
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Erro ao calcular a prévia do grupo do Entra.");
            var msg = ex is InvalidOperationException
                ? ex.Message
                : "Não foi possível consultar o grupo do Entra agora. Veja os logs para detalhes.";
            return new { error = msg };
        }
    }

    /// <summary>Recalcula e aplica a reconciliação do grupo (mesma trava e mesmo DryRun do SyncWorker).</summary>
    private async Task<bool> ReconciliarGrupoManual(string quem, List<string> partes)
    {
        try
        {
            var plan = await _grupo.CalcularAsync(await _store.GetAll());

            _logger.LogWarning(
                "Reconciliação manual do grupo do Entra iniciada por {Quem}: {Add} a adicionar, {Rem} a remover.",
                quem, plan.ToAdd.Count, plan.ToRemove.Count);

            var r = await _grupo.AplicarAsync(plan, $"manual por {quem}");

            var texto = (r.DryRun ? "Grupo Entra [simulação, nada alterado]: " : "Grupo Entra: ")
                + $"{r.Adicionados} adicionado(s), {r.Removidos} removido(s)"
                + (r.NaoEncontrados > 0 ? $", {r.NaoEncontrados} não encontrado(s) no Entra" : "")
                + (r.RemocoesBloqueadas ? ". Remoções bloqueadas pela trava de segurança" : "")
                + ".";

            if (r.Erros > 0)
                texto += $" {r.Erros} falha(s):\n" + string.Join("\n", r.Falhas.Take(10).Select(f => "• " + f));

            partes.Add(texto);
            return r.Erros > 0 || r.RemocoesBloqueadas;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro na reconciliação manual do grupo do Entra iniciada por {Quem}.", quem);
            partes.Add(ex is InvalidOperationException
                ? ex.Message
                : "Erro ao reconciliar o grupo do Entra. Veja os logs para detalhes.");
            return true;
        }
    }

    private async Task<bool> RemoverOrfaosSelecionados(HashSet<string> selecionados, string quem, List<string> partes)
    {
        try
        {
            var report = await _sync.FindOrphansAsync();

            var paraRemover = report.ToRemove
                .Where(o => selecionados.Contains(o.Id))
                .ToList();

            var ignorados = selecionados.Count - paraRemover.Count;

            _logger.LogWarning(
                "Sincronização manual iniciada por {Quem}: {Count} órfão(s) a remover ({Ignorados} da lista original já não eram órfãos).",
                quem, paraRemover.Count, ignorados);

            var (removed, errors, failures) = await _sync.RemoveOrphansAsync(paraRemover, $"manual por {quem}");

            if (errors == 0)
            {
                partes.Add($"Sincronização concluída: {removed} usuário(s) removido(s) do SASE."
                    + (ignorados > 0 ? $" {ignorados} ignorado(s) por não serem mais órfãos." : ""));
                return false;
            }

            partes.Add($"{removed} removido(s), {errors} falha(s):\n" + string.Join("\n", failures.Take(10).Select(f => "• " + f)));
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro na sincronização manual iniciada por {Quem}.", quem);
            partes.Add(ex is InvalidOperationException
                ? ex.Message
                : "Erro ao executar a sincronização. Veja os logs para detalhes.");
            return true;
        }
    }

    public async Task OnGet()
    {
        await LoadUsers();
    }

    public async Task<IActionResult> OnPostRemove(Guid id, string? observacao)
    {
        var brasilia = TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time");
        var dataBrasilia = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, brasilia);

        var texto = $"{dataBrasilia:dd/MM/yyyy HH:mm} Horário de Brasília";

        var result = await _service.Remove(id, $"Removido manualmente em {texto}", observacao);

        if (!result.Success)
        {
            ToastMessage = result.Error;
            ToastType = "error";
            return RedirectToPage();
        }

        ToastMessage = "Usuário removido com sucesso.";
        ToastType = "success";

        return RedirectToPage();
    }

    public IActionResult OnPostLogout()
    {
        return SignOut(
            new AuthenticationProperties
            {
                RedirectUri = "/"
            },
            CookieAuthenticationDefaults.AuthenticationScheme,
            OpenIdConnectDefaults.AuthenticationScheme
        );
    }

    public async Task<IActionResult> OnPostReactivate(
        Guid id, int durationDays = 30, string? name = null, string? lastName = null,
        List<string>? groups = null, bool groupsProvided = false)
    {
        List<string>? selectedGroups = null;

        if (groupsProvided)
        {
            // Só aceita IDs de grupos que existem no SASE
            var validIds = (await _groupCache.GetAsync())
                .Select(g => g.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Sem a lista de grupos do SASE não dá para validar: não reativa sem grupos por engano
            if (validIds.Count == 0)
            {
                ToastMessage = "Não foi possível carregar os grupos do SASE. Tente novamente em instantes.";
                ToastType = "error";
                return RedirectToPage();
            }

            selectedGroups = (groups ?? [])
                .Where(validIds.Contains)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var result = await _service.Reactivate(id, durationDays, name, lastName, selectedGroups);

        if (!result.Success)
        {
            ToastMessage = result.Error;
            ToastType = "error";
            return RedirectToPage();
        }

        ToastMessage = "Usuário reativado com sucesso.";
        ToastType = "success";

        return RedirectToPage();
    }

    private async Task LoadUsers()
    {
        AvisoSegredoEntra = MontarAvisoSegredo(_grupoOptions, BrasiliaTime.Today(DateTime.UtcNow));
        AllGroups = await _groupCache.GetAsync();

        Users = (await _store.GetAll())
        .OrderBy(u => u.ST_USUARIO == UserStatus.Removed ? 1 : 0)
        .ThenByDescending(u => u.DH_CRIACAO)
        .ToList();

        // Tooltip não essencial: a lista não pode cair se o script 08 ainda não rodou ou o banco falhar aqui
        try
        {
            Ciclos = await _avisos.GetLatestCyclesAsync(HttpContext.RequestAborted);
        }
        catch (Exception ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            _logger.LogWarning("Não foi possível carregar os avisos de expiração para a grid: {Erro}", ex.GetBaseException().Message);
            Ciclos = new();
        }
    }
}