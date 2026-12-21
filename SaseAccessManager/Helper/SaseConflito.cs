using SaseAccessManager.Services;

namespace SaseAccessManager.Helper;

/// <summary>
/// Mensagens para quando o SASE responde que o e-mail já existe (409),
/// mas não há conta ativa para importar.
/// </summary>
/// <remarks>
/// Observado em produção: o SASE reaproveita uma conta encerrada que tenha o mesmo e-mail
/// (mesmo id, só muda a data). O que bloqueia é o endereço ser o login (username) de uma
/// conta encerrada cadastrada com outro e-mail, como as criadas a partir do Azure.
/// </remarks>
public static class SaseConflito
{
    public static string Mensagem(SaseUserLookup lookup, string email) => lookup.Status switch
    {
        SaseLookupStatus.Terminated when LoginDeOutraConta(lookup, email, out var emailDaConta) =>
            $"O endereço {email} já é o login de uma conta encerrada no SASE, cadastrada com o e-mail {emailDaConta}. " +
            "O SASE não deixa criar outra conta com esse login. Peça ao suporte do Harmony SASE para remover essa conta encerrada definitivamente e tente de novo.",
        SaseLookupStatus.Terminated =>
            $"O SASE recusou a criação de {email}. Existe uma conta encerrada com esse e-mail, que normalmente o SASE reaproveita. " +
            "Tente novamente em instantes; se continuar, verifique a conta no portal do SASE.",
        SaseLookupStatus.Failed =>
            $"O SASE informou que o e-mail {email} já existe, mas a consulta para localizar a conta falhou ({lookup.Error}). Tente novamente em instantes.",
        _ =>
            $"O SASE informou que o e-mail {email} já existe, mas a busca não retornou nenhuma conta com esse e-mail ou login. Verifique no portal do SASE."
    };

    private static bool LoginDeOutraConta(SaseUserLookup lookup, string email, out string emailDaConta)
    {
        emailDaConta = lookup.User?.Email ?? "";
        return emailDaConta.Length > 0 && !emailDaConta.Equals(email, StringComparison.OrdinalIgnoreCase);
    }
}
