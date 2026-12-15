using SaseAccessManager.Helper;
using SaseAccessManager.Models;
using SaseAccessManager.Notifications;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests.Fakes;

/// <summary>IAvisoStore em memória, com a mesma semântica do PostgresAvisoStore.</summary>
public class FakeAvisoStore : IAvisoStore
{
    private readonly List<TemporarySaseUser> _users;

    public List<AvisoExpiracao> Avisos { get; } = new();
    public List<LinkRenovacao> Links { get; } = new();
    public bool LockOcupado { get; set; }
    public int Writes { get; private set; }

    public FakeAvisoStore(List<TemporarySaseUser> users)
    {
        _users = users;
    }

    public Task<AvisoExpiracao> GetOrCreateCycleAsync(Guid userId, DateTime expiracaoUtc, CancellationToken ct)
    {
        var aviso = Avisos.FirstOrDefault(a => a.ID_USUARIO_SASE == userId && a.DH_EXPIRACAO_REFERENCIA == expiracaoUtc);
        if (aviso == null)
        {
            aviso = new AvisoExpiracao
            {
                ID_AVISO_EXPIRACAO = Guid.NewGuid(),
                ID_USUARIO_SASE = userId,
                DH_EXPIRACAO_REFERENCIA = expiracaoUtc
            };
            Avisos.Add(aviso);
            Writes++;
        }
        return Task.FromResult(Copy(aviso));
    }

    public Task<LinkRenovacao> GetOrCreateLinkAsync(Guid avisoId, string emailChefia, DateTime nowUtc, CancellationToken ct)
    {
        var email = EmailNormalizer.Normalize(emailChefia);
        var link = Links.FirstOrDefault(l => l.ID_AVISO_EXPIRACAO == avisoId && l.DS_EMAIL_CHEFIA == email);
        if (link == null)
        {
            link = new LinkRenovacao
            {
                ID_LINK_RENOVACAO = Guid.NewGuid(),
                ID_AVISO_EXPIRACAO = avisoId,
                DS_EMAIL_CHEFIA = email,
                DH_CRIACAO = nowUtc
            };
            Links.Add(link);
            Writes++;
        }
        return Task.FromResult(Copy(link));
    }

    public Task MarkLinkSentAsync(Guid linkId, NoticeKind kind, DateTime nowUtc, CancellationToken ct)
    {
        var link = Links.Single(l => l.ID_LINK_RENOVACAO == linkId);
        if (kind == NoticeKind.Aviso) link.DH_ENVIO_AVISO = nowUtc; else link.DH_ENVIO_LEMBRETE = nowUtc;
        Writes++;
        return Task.CompletedTask;
    }

    public Task MarkUserSentAsync(Guid avisoId, NoticeKind kind, DateTime nowUtc, CancellationToken ct)
    {
        var aviso = Avisos.Single(a => a.ID_AVISO_EXPIRACAO == avisoId);
        if (kind == NoticeKind.Aviso) aviso.DH_ENVIO_AVISO_USUARIO = nowUtc; else aviso.DH_ENVIO_LEMBRETE_USUARIO = nowUtc;
        Writes++;
        return Task.CompletedTask;
    }

    public Task<LinkContext?> GetLinkContextAsync(Guid linkId, CancellationToken ct)
    {
        var link = Links.FirstOrDefault(l => l.ID_LINK_RENOVACAO == linkId);
        if (link == null) return Task.FromResult<LinkContext?>(null);

        var aviso = Avisos.Single(a => a.ID_AVISO_EXPIRACAO == link.ID_AVISO_EXPIRACAO);
        var user = _users.FirstOrDefault(u => u.ID_USUARIO_SASE == aviso.ID_USUARIO_SASE);
        if (user == null) return Task.FromResult<LinkContext?>(null);

        return Task.FromResult<LinkContext?>(new LinkContext(Copy(link), Copy(aviso), user));
    }

    public Task<RenewOutcome> TryRenewAsync(Guid avisoId, Guid userId, DateTime expiracaoReferenciaUtc, int dias,
        string emailRenovador, DateTime nowUtc, CancellationToken ct)
    {
        var aviso = Avisos.Single(a => a.ID_AVISO_EXPIRACAO == avisoId);
        if (aviso.DH_RENOVACAO != null)
            return Task.FromResult(RenewOutcome.AlreadyRenewed);

        var user = _users.FirstOrDefault(u => u.ID_USUARIO_SASE == userId);
        if (user == null ||
            user.DH_EXPIRACAO != expiracaoReferenciaUtc ||
            user.ST_USUARIO != UserStatus.Active ||
            user.DH_EXPIRACAO <= nowUtc)
            return Task.FromResult(RenewOutcome.StateChanged);

        aviso.DH_RENOVACAO = nowUtc;
        aviso.DS_EMAIL_RENOVADOR = EmailNormalizer.Normalize(emailRenovador);
        aviso.NR_DIAS_RENOVACAO = dias;
        user.DH_EXPIRACAO = user.DH_EXPIRACAO.AddDays(dias);
        Writes++;
        return Task.FromResult(RenewOutcome.Renewed);
    }

    public Task<Dictionary<Guid, CycleSummary>> GetLatestCyclesAsync(CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<List<AvisoExpiracao>> GetRenovacoesAsync(DateTime inicioUtc, DateTime fimUtc, CancellationToken ct) =>
        Task.FromResult(Avisos.Where(a => a.DH_RENOVACAO >= inicioUtc && a.DH_RENOVACAO < fimUtc).Select(Copy).ToList());

    public Task<IAsyncDisposable?> TryAcquireRunLockAsync(CancellationToken ct) =>
        Task.FromResult<IAsyncDisposable?>(LockOcupado ? null : new NoopDisposable());

    private static AvisoExpiracao Copy(AvisoExpiracao a) => new()
    {
        ID_AVISO_EXPIRACAO = a.ID_AVISO_EXPIRACAO,
        ID_USUARIO_SASE = a.ID_USUARIO_SASE,
        DH_EXPIRACAO_REFERENCIA = a.DH_EXPIRACAO_REFERENCIA,
        DH_ENVIO_AVISO_USUARIO = a.DH_ENVIO_AVISO_USUARIO,
        DH_ENVIO_LEMBRETE_USUARIO = a.DH_ENVIO_LEMBRETE_USUARIO,
        DH_RENOVACAO = a.DH_RENOVACAO,
        DS_EMAIL_RENOVADOR = a.DS_EMAIL_RENOVADOR,
        NR_DIAS_RENOVACAO = a.NR_DIAS_RENOVACAO
    };

    private static LinkRenovacao Copy(LinkRenovacao l) => new()
    {
        ID_LINK_RENOVACAO = l.ID_LINK_RENOVACAO,
        ID_AVISO_EXPIRACAO = l.ID_AVISO_EXPIRACAO,
        DS_EMAIL_CHEFIA = l.DS_EMAIL_CHEFIA,
        DH_CRIACAO = l.DH_CRIACAO,
        DH_ENVIO_AVISO = l.DH_ENVIO_AVISO,
        DH_ENVIO_LEMBRETE = l.DH_ENVIO_LEMBRETE
    };

    private sealed class NoopDisposable : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
