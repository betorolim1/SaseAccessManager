using SaseAccessManager.Helper;
using SaseAccessManager.Models;
using SaseAccessManager.Notifications.Email;
using SaseAccessManager.Services;

namespace SaseAccessManager.Notifications
{
    public enum RenewalStatus
    {
        Valido,
        LinkInvalido,
        JaRenovado,
        PrazoAlterado,
        AcessoEncerrado,
        DiasInvalidos,
        Renovado
    }

    public record RenewalView(
        RenewalStatus Status,
        string? NomeCompleto = null,
        string? EmailUsuario = null,
        DateTime? ExpiracaoUtc = null,
        string? Renovador = null,
        DateTime? RenovadoEmUtc = null,
        int? Dias = null);

    /// <summary>Validação e renovação pelo link da chefia (página anônima /Renovacao/{token}).</summary>
    public class RenewalService
    {
        public const int MinDias = 1;
        public const int MaxDias = 365;

        private readonly IAvisoStore _store;
        private readonly IEmailSender _email;
        private readonly RenewalTokenService _tokens;
        private readonly IAuditor _auditor;
        private readonly ILogger<RenewalService> _logger;

        public RenewalService(
            IAvisoStore store, IEmailSender email, RenewalTokenService tokens, IAuditor auditor,
            ILogger<RenewalService> logger)
        {
            _store = store;
            _email = email;
            _tokens = tokens;
            _auditor = auditor;
            _logger = logger;
        }

        /// <summary>Só lê: nunca escreve no banco (o GET da página pode ser aberto por antivírus de e-mail).</summary>
        public async Task<RenewalView> InspectAsync(string? token, DateTime nowUtc, CancellationToken ct)
        {
            var (view, _) = await LoadAsync(token, nowUtc, ct);
            return view;
        }

        public async Task<RenewalView> RenewAsync(string? token, int dias, DateTime nowUtc, CancellationToken ct)
        {
            var (view, context) = await LoadAsync(token, nowUtc, ct);
            if (view.Status != RenewalStatus.Valido)
                return view;

            if (dias < MinDias || dias > MaxDias)
                return view with { Status = RenewalStatus.DiasInvalidos };

            var ctx = context!;
            var user = ctx.User;
            var renovador = ctx.Link.DS_EMAIL_CHEFIA;

            var outcome = await _store.TryRenewAsync(
                ctx.Aviso.ID_AVISO_EXPIRACAO, user.ID_USUARIO_SASE, ctx.Aviso.DH_EXPIRACAO_REFERENCIA,
                dias, renovador, nowUtc, ct);

            if (outcome != RenewOutcome.Renewed)
            {
                // Outra chefia renovou, ou o usuário mudou entre a leitura e a gravação: mostra o estado atual
                var (current, _) = await LoadAsync(token, nowUtc, ct);
                return current;
            }

            var novaExpiracao = ctx.Aviso.DH_EXPIRACAO_REFERENCIA.AddDays(dias);

            _logger.LogInformation("Renovação pela chefia: {Renovador} renovou {Usuario} por {Dias} dias, até {Data}.",
                renovador, user.DS_EMAIL, dias, BrasiliaTime.Format(novaExpiracao));

            // O autor é a dona do link, mesmo que outra pessoa esteja logada no SAM neste navegador
            await _auditor.RegistrarAsync(new AuditoriaEvento(
                AuditoriaAcao.Renovacao, user.DS_EMAIL, user.ID_USUARIO_SASE, true,
                $"{dias} dias, até {BrasiliaTime.Format(novaExpiracao)}", AuditoriaOrigem.Chefia,
                new AuditoriaAutor(renovador, renovador, AuditoriaOrigem.Chefia)));

            // A renovação já está gravada: as confirmações saem mesmo se a chefia fechar a página
            await SendConfirmationsAsync(user, renovador, dias, novaExpiracao, CancellationToken.None);

            return view with
            {
                Status = RenewalStatus.Renovado,
                ExpiracaoUtc = novaExpiracao,
                Renovador = renovador,
                RenovadoEmUtc = nowUtc,
                Dias = dias
            };
        }

        private async Task<(RenewalView View, LinkContext? Context)> LoadAsync(string? token, DateTime nowUtc, CancellationToken ct)
        {
            if (!_tokens.TryRead(token, out var linkId))
                return (new RenewalView(RenewalStatus.LinkInvalido), null);

            var ctx = await _store.GetLinkContextAsync(linkId, ct);
            if (ctx == null)
                return (new RenewalView(RenewalStatus.LinkInvalido), null);

            var user = ctx.User;

            // Link gerado para o próprio usuário (cadastro inválido): nunca permite autorrenovação
            if (ctx.Link.DS_EMAIL_CHEFIA == EmailNormalizer.Normalize(user.DS_EMAIL))
                return (new RenewalView(RenewalStatus.LinkInvalido), null);

            var baseView = new RenewalView(
                RenewalStatus.Valido,
                $"{user.NM_USUARIO} {user.NM_SOBRENOME}".Trim(),
                user.DS_EMAIL,
                user.DH_EXPIRACAO);

            if (ctx.Aviso.DH_RENOVACAO != null)
                return (baseView with
                {
                    Status = RenewalStatus.JaRenovado,
                    Renovador = ctx.Aviso.DS_EMAIL_RENOVADOR,
                    RenovadoEmUtc = ctx.Aviso.DH_RENOVACAO,
                    Dias = ctx.Aviso.NR_DIAS_RENOVACAO
                }, ctx);

            if (user.ST_USUARIO != UserStatus.Active || user.DH_EXPIRACAO <= nowUtc)
                return (baseView with { Status = RenewalStatus.AcessoEncerrado }, ctx);

            if (user.DH_EXPIRACAO != ctx.Aviso.DH_EXPIRACAO_REFERENCIA)
                return (baseView with { Status = RenewalStatus.PrazoAlterado }, ctx);

            return (baseView, ctx);
        }

        private async Task SendConfirmationsAsync(TemporarySaseUser user, string renovador, int dias, DateTime novaExpiracao, CancellationToken ct)
        {
            var destinatarios = new[] { user.DS_EMAIL_CHEFIA_1, user.DS_EMAIL_CHEFIA_2, user.DS_EMAIL }
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Select(e => EmailNormalizer.Normalize(e!))
                .Distinct()
                .ToList();

            await TrySendAsync(EmailTemplates.ConfirmacaoRenovacao(user, destinatarios, renovador, dias, novaExpiracao), ct);
        }

        private async Task TrySendAsync(EmailMessage message, CancellationToken ct)
        {
            try
            {
                await _email.SendAsync(message, ct);
            }
            catch (Exception ex)
            {
                // A renovação já foi gravada; falha (ou timeout) no e-mail só fica registrada
                _logger.LogError(ex, "Falha ao enviar confirmação de renovação para {Destino}: {Erro}",
                    string.Join(", ", message.To), ex.GetBaseException().Message);
            }
        }
    }
}
