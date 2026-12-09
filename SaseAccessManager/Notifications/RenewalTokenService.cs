using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace SaseAccessManager.Notifications
{
    /// <summary>
    /// Token do link de renovação: base64url(id do link) + "." + base64url(HMAC-SHA256(chave, id)).
    /// Pode ser regerado a partir do banco, por isso o lembrete reaproveita o mesmo link.
    /// A validade (uso único, prazo) é decidida pelo estado do banco, não pelo token.
    /// </summary>
    public class RenewalTokenService
    {
        private const int MinKeyBytes = 32;

        private readonly NotificacaoOptions _options;

        public RenewalTokenService(IOptions<NotificacaoOptions> options)
        {
            _options = options.Value;
        }

        public string Create(Guid linkId)
        {
            var id = linkId.ToByteArray();
            return $"{Base64Url.EncodeToString(id)}.{Base64Url.EncodeToString(Sign(id))}";
        }

        public bool TryRead(string? token, out Guid linkId)
        {
            linkId = Guid.Empty;

            if (string.IsNullOrWhiteSpace(token))
                return false;

            var parts = token.Split('.');
            if (parts.Length != 2)
                return false;

            byte[] id, signature;
            try
            {
                id = Base64Url.DecodeFromChars(parts[0]);
                signature = Base64Url.DecodeFromChars(parts[1]);
            }
            catch (FormatException)
            {
                return false;
            }

            if (id.Length != 16 || !CryptographicOperations.FixedTimeEquals(signature, Sign(id)))
                return false;

            linkId = new Guid(id);
            return true;
        }

        public string BuildUrl(Guid linkId) =>
            $"{_options.UrlBase.TrimEnd('/')}/Renovacao/{Create(linkId)}";

        private byte[] Sign(byte[] data) => HMACSHA256.HashData(Key(), data);

        private byte[] Key()
        {
            byte[] key;
            try
            {
                key = NotificacaoOptions.IsUnset(_options.ChaveAssinatura)
                    ? []
                    : Convert.FromBase64String(_options.ChaveAssinatura);
            }
            catch (FormatException)
            {
                throw new InvalidOperationException("Notificacao:ChaveAssinatura não está em base64.");
            }

            if (key.Length < MinKeyBytes)
                throw new InvalidOperationException(
                    $"Notificacao:ChaveAssinatura precisa ter pelo menos {MinKeyBytes} bytes (base64).");

            return key;
        }
    }
}
