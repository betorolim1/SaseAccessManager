using System.Text.Encodings.Web;
using SaseAccessManager.Helper;
using SaseAccessManager.Models;
using SaseAccessManager.Notifications.Email;

namespace SaseAccessManager.Notifications
{
    /// <summary>Textos dos e-mails. Todo dado variável no HTML passa por HtmlEncoder.</summary>
    public static class EmailTemplates
    {
        private const string Rodape =
            "<p style=\"color:#666;font-size:12px\">Mensagem automática do SAM (SaseAccessManager) — CGSIC/MAPA. Não responda este e-mail.</p>";

        public static EmailMessage AvisoChefia(TemporarySaseUser u, string chefia, string url, DateTime nowUtc, NoticeKind kind)
        {
            var nome = NomeCompleto(u);
            var data = BrasiliaTime.Format(u.DH_EXPIRACAO);

            var body =
                $"<p>Prezada chefia,</p>" +
                $"<p>O acesso à VPN de <strong>{E(nome)}</strong> ({E(u.DS_EMAIL)}) {Prazo(u, nowUtc)}.</p>" +
                $"<p>Se esse acesso ainda for necessário, renove pelo link abaixo:</p>" +
                $"<p><a href=\"{E(url)}\">{E(url)}</a></p>" +
                $"<p>O link só funciona na rede interna ou pela VPN, e pode ser usado uma única vez.</p>" +
                $"<p>Se não for necessário renovar, não é necessário fazer nada: o acesso será encerrado automaticamente na data de expiração.</p>" +
                Rodape;

            return new EmailMessage([chefia], Prefixo(kind) + $"Acesso VPN de {nome} vence em {data}", Html(body));
        }

        public static EmailMessage AvisoUsuario(TemporarySaseUser u, DateTime nowUtc, NoticeKind kind)
        {
            var data = BrasiliaTime.Format(u.DH_EXPIRACAO);

            var body =
                $"<p>Olá, {E(NomeCompleto(u))}.</p>" +
                $"<p>Seu acesso à VPN {Prazo(u, nowUtc)}.</p>" +
                $"<p>Sua chefia foi avisada e pode renovar o acesso, se ainda for necessário. " +
                $"Caso precise continuar usando a VPN, fale com sua chefia.</p>" +
                Rodape;

            return new EmailMessage([u.DS_EMAIL], Prefixo(kind) + $"Seu acesso VPN vence em {data}", Html(body));
        }

        public static EmailMessage ConfirmacaoRenovacao(TemporarySaseUser u, IReadOnlyList<string> to, string renovador, int dias, DateTime novaExpiracaoUtc)
        {
            var nome = NomeCompleto(u);
            var data = BrasiliaTime.Format(novaExpiracaoUtc);

            var body =
                $"<p>O acesso à VPN de <strong>{E(nome)}</strong> ({E(u.DS_EMAIL)}) foi renovado por {E(renovador)} " +
                $"por {dias} dias.</p>" +
                $"<p>Nova data de expiração: <strong>{data}</strong>.</p>" +
                Rodape;

            return new EmailMessage(to, $"Acesso VPN de {nome} renovado até {data}", Html(body));
        }

        public static EmailMessage AvisoEquipe(string equipe, TemporarySaseUser u, string renovador, int dias, DateTime novaExpiracaoUtc)
        {
            var nome = NomeCompleto(u);
            var data = BrasiliaTime.Format(novaExpiracaoUtc);

            var body =
                $"<p>A chefia <strong>{E(renovador)}</strong> renovou o acesso à VPN de {E(nome)} ({E(u.DS_EMAIL)}) " +
                $"por {dias} dias.</p>" +
                $"<p>Nova data de expiração: <strong>{data}</strong>.</p>" +
                Rodape;

            return new EmailMessage([equipe], $"[SAM] {renovador} renovou o acesso de {nome} por {dias} dias", Html(body));
        }

        private static string Prazo(TemporarySaseUser u, DateTime nowUtc)
        {
            var dias = BrasiliaTime.DiasRestantes(u.DH_EXPIRACAO, nowUtc);
            var data = BrasiliaTime.Format(u.DH_EXPIRACAO);

            return dias switch
            {
                <= 0 => $"vence hoje, {data}",
                1 => $"vence amanhã, {data}",
                _ => $"vence em {dias} dias, em {data}"
            };
        }

        private static string Prefixo(NoticeKind kind) => kind == NoticeKind.Lembrete ? "Lembrete: " : "";

        private static string NomeCompleto(TemporarySaseUser u) => $"{u.NM_USUARIO} {u.NM_SOBRENOME}".Trim();

        private static string E(string? s) => HtmlEncoder.Default.Encode(s ?? "");

        private static string Html(string body) =>
            $"<html><body style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#222\">{body}</body></html>";
    }
}
