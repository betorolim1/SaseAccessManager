using SaseAccessManager.Cache;
using SaseAccessManager.DTOs;
using SaseAccessManager.Helper;
using SaseAccessManager.Models;
using SaseAccessManager.Results;

namespace SaseAccessManager.Services
{
    public class UserService
    {
        private readonly PostgresUserStore _store;
        private readonly ISaseClient _sase;

        private static readonly HashSet<string> AzureDomains = new(StringComparer.OrdinalIgnoreCase)
        {
            "agro.gov.br",
            "inmet.gov.br",
            "mpa.gov.br",
            "mda.gov.br",
            "apoio.agro.gov.br"
        };

        private readonly IEntraGroupService _group;
        private readonly IHttpContextAccessor _http;
        private readonly IAuditor _auditor;
        private readonly ISaseGroupCache _grupos;
        private readonly ILogger<UserService> _logger;

        public UserService(
            PostgresUserStore store, ISaseClient sase, IEntraGroupService group,
            IHttpContextAccessor http, IAuditor auditor, ISaseGroupCache grupos, ILogger<UserService> logger)
        {
            _store = store;
            _sase = sase;
            _group = group;
            _http = http;
            _auditor = auditor;
            _grupos = grupos;
            _logger = logger;
        }

        /// <summary>Quem disparou a operação, para o log do grupo do Entra.</summary>
        private string Origem => _http.HttpContext is { } ctx
            ? $"manual por {ctx.User.Identity?.Name ?? "usuário desconhecido"}"
            : "ExpirationWorker";

        private const string GrupoEntra = "grupo Allow Sase VPN do Entra";

        // Sem requisição web, quem chama este serviço é o ExpirationWorker
        private Task Auditar(string acao, TemporarySaseUser user, bool sucesso, string? detalhe) =>
            _auditor.RegistrarAsync(new AuditoriaEvento(
                acao, user.DS_EMAIL, user.ID_USUARIO_SASE, sucesso, detalhe, AuditoriaOrigem.Expiracao));

        private Task AuditarExcecao(string acao, TemporarySaseUser user, Exception ex, params string?[] jaFeito) =>
            Auditar(acao, user, false, AuditoriaTexto.Juntar([$"Erro inesperado: {ex.GetBaseException().Message}", .. jaFeito]));

        /// <summary>
        /// Executa uma concessão de acesso e registra o resultado. Conta que já existe ativa no SASE só é registrada
        /// aqui na API: a tela oferece a importação, que tem registro próprio.
        /// </summary>
        private async Task<OperationResult<TemporarySaseUser>> AuditarConcessao(
            string acao, TemporarySaseUser user, Func<Task<OperationResult<TemporarySaseUser>>> conceder)
        {
            OperationResult<TemporarySaseUser> result;
            try
            {
                result = await conceder();
            }
            catch (Exception ex)
            {
                await AuditarExcecao(acao, user, ex);
                throw;
            }

            if (result.Success)
                await Auditar(acao, user, true, AuditoriaTexto.Concessao(user, await NomesDosGrupos()));
            else if (!result.UserAlreadyExistsInSase)
                await Auditar(acao, user, false, result.Error);
            else if (_http.HttpContext?.Request.Path.StartsWithSegments("/api") == true)
                await Auditar(acao, user, false, "Usuário já existe no SASE.");

            return result;
        }

        /// <summary>Id → nome dos grupos do SASE, só para o texto da auditoria: se falhar ou demorar, o texto fica com os ids.</summary>
        private async Task<IReadOnlyDictionary<string, string>> NomesDosGrupos()
        {
            try
            {
                return (await _grupos.GetAsync().WaitAsync(TimeSpan.FromSeconds(3))).DistinctBy(g => g.Id).ToDictionary(g => g.Id, g => g.Name);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Auditoria: nomes dos grupos indisponíveis, usando os ids.");
                return new Dictionary<string, string>();
            }
        }

        /// <summary>
        /// Tira do grupo do Entra, exceto se outra conta ativa no SAM (ou da whitelist) leva ao mesmo UPN:
        /// a pessoa continua com acesso pela outra conta.
        /// </summary>
        private async Task<EntraGroupResult> RemoverDoGrupoSeLivre(string email, Guid ignorarId, string origem)
        {
            if (!_group.Enabled)
                return EntraGroupResult.Desabilitado;

            var upn = EntraGroupService.MapearParaUpn(email);

            if (upn is not null)
            {
                var users = await _store.GetAll();

                var outraConta = users
                    .Where(u => u.ST_USUARIO == UserStatus.Active && u.ID_USUARIO_SASE != ignorarId)
                    .Select(u => u.DS_EMAIL)
                    .Concat(SaseSyncService.WhitelistEmails)
                    .FirstOrDefault(e => string.Equals(EntraGroupService.MapearParaUpn(e), upn, StringComparison.OrdinalIgnoreCase));

                if (outraConta is not null)
                {
                    _logger.LogInformation(
                        "Grupo Entra: {Email} mantido no grupo porque {Outra} também leva ao UPN {Upn} ({Origem}).",
                        email, outraConta, upn, origem);
                    return new EntraGroupResult(EntraGroupStatus.Ignorado, upn);
                }
            }

            return await _group.RemoverAsync(email, origem);
        }

        private static readonly System.ComponentModel.DataAnnotations.EmailAddressAttribute EmailValidator = new();

        /// <summary>
        /// Normaliza e valida as chefias: pelo menos 1 obrigatória, formato de e-mail,
        /// sem duplicidade e diferente do próprio usuário. Se só a 2ª vier preenchida, ela vira a 1ª.
        /// </summary>
        public static (bool Ok, string? Error, string? Chefia1, string? Chefia2) NormalizeChefias(
            string? chefia1, string? chefia2, string? userEmail = null)
        {
            static string? Clean(string? s) =>
                string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToLowerInvariant();

            var c1 = Clean(chefia1);
            var c2 = Clean(chefia2);

            if (c1 is null && c2 is not null)
            {
                c1 = c2;
                c2 = null;
            }

            if (c1 is null)
                return (false, "Informe o email de pelo menos uma chefia imediata.", null, null);

            foreach (var c in new[] { c1, c2 })
            {
                if (c is not null && (c.Length > 254 || !EmailValidator.IsValid(c) || !c.Contains('.')))
                    return (false, $"Email de chefia inválido: {c}", null, null);
            }

            if (c2 == c1)
                c2 = null;

            var self = Clean(userEmail);
            if (self is not null && (c1 == self || c2 == self))
                return (false, "O usuário não pode ser cadastrado como a própria chefia.", null, null);

            return (true, null, c1, c2);
        }

        public async Task<OperationResult<TemporarySaseUser>> Create(
            string email, string? name, string? lastName, int durationDays, List<string> accessGroups,
            string? chamado = null, string? chefia1 = null, string? chefia2 = null)
        {
            var chefias = NormalizeChefias(chefia1, chefia2, email);
            if (!chefias.Ok)
                return OperationResult<TemporarySaseUser>.Fail(chefias.Error!);

            accessGroups = accessGroups
                .Where(g => !string.IsNullOrWhiteSpace(g) && g != "All Users")
                .Select(g => g.Trim())
                .Distinct()
                .ToList();

            var users = await _store.GetAll();

            email = email.Trim().ToLowerInvariant();

            var alreadyActive = users.Any(u =>
                u.DS_EMAIL.Equals(email, StringComparison.OrdinalIgnoreCase) &&
                u.ST_USUARIO == UserStatus.Active);

            if (alreadyActive)
                return OperationResult<TemporarySaseUser>
                    .Fail("Já existe um usuário ativo com este e-mail.");

            if (email.Length > 254)
                return OperationResult<TemporarySaseUser>.Fail("Email excede o limite.");

            if (name?.Length > 100)
                return OperationResult<TemporarySaseUser>.Fail("Nome excede o limite.");

            if (lastName?.Length > 100)
                return OperationResult<TemporarySaseUser>.Fail("Sobrenome excede o limite.");

            var user = new TemporarySaseUser
            {
                ID_USUARIO_SASE = Guid.NewGuid(),
                DS_EMAIL = email,
                NM_USUARIO = name,
                NM_SOBRENOME = lastName,
                DH_CRIACAO = DateTime.UtcNow,
                DH_EXPIRACAO = DateTime.UtcNow.AddDays(durationDays),
                ST_USUARIO = UserStatus.Active,
                DS_GRUPO_ACESSO = accessGroups,
                DS_CHAMADO = chamado,
                DS_EMAIL_CHEFIA_1 = chefias.Chefia1,
                DS_EMAIL_CHEFIA_2 = chefias.Chefia2
            };

            return await AuditarConcessao(AuditoriaAcao.Criacao, user,
                () => ConcederComGrupoEntra(user, () => CriarNoSase(user, accessGroups)));
        }

        /// <summary>
        /// Ordem da concessão: 1) grupo do Entra → 2) Harmony. Se o grupo falhar, nem chama o Harmony;
        /// se o Harmony falhar (erro ou exceção), desfaz a entrada no grupo.
        /// </summary>
        private async Task<OperationResult<TemporarySaseUser>> ConcederComGrupoEntra(
            TemporarySaseUser user, Func<Task<OperationResult<TemporarySaseUser>>> concederNoHarmony)
        {
            var origem = Origem;
            var grupo = await _group.AdicionarAsync(user.DS_EMAIL, origem);
            if (grupo.Falhou)
                return OperationResult<TemporarySaseUser>.Fail($"Erro ao adicionar ao {GrupoEntra}: {grupo.Error}");

            var desfazer = grupo.Status == EntraGroupStatus.Ok;
            try
            {
                var result = await concederNoHarmony();
                if (result.Success)
                    desfazer = false;
                return result;
            }
            finally
            {
                if (desfazer)
                    await RemoverDoGrupoSeLivre(user.DS_EMAIL, user.ID_USUARIO_SASE, $"{origem}, desfazendo após falha no Harmony");
            }
        }

        private async Task<OperationResult<TemporarySaseUser>> CriarNoSase(TemporarySaseUser user, List<string> accessGroups)
        {
            var email = user.DS_EMAIL;
            var request = BuildSaseRequest(user);
            var result = await _sase.CreateUser(request);

            if (result.AlreadyExists)
            {
                var lookup = await _sase.LookupUserByEmailAsync(email);
                if (lookup.Status != SaseLookupStatus.Active)
                {
                    _logger.LogWarning("Criação de {Email} bloqueada: SASE diz que já existe, busca retornou {Status}",
                        email, lookup.Status);
                    return OperationResult<TemporarySaseUser>.Fail(SaseConflito.Mensagem(lookup, email));
                }
                var saseUser = lookup.User!;

                // Busca grupos diretamente da API (sem cache) para garantir dados atualizados
                var allGroups = await _sase.GetGroupsAsync(CancellationToken.None);
                var existingGroupIds = allGroups
                    .Where(g => g.Users.Contains(saseUser.Id) &&
                                !string.Equals(g.Name, "All Users", StringComparison.OrdinalIgnoreCase))
                    .Select(g => g.Id)
                    .ToList();

                return OperationResult<TemporarySaseUser>.ExistsInSase(saseUser.Id, existingGroupIds);
            }

            if (!result.Success)
                return OperationResult<TemporarySaseUser>
                    .Fail($"Erro ao criar usuário no SASE: {result.Error}");

            if (result.UserId is null)
            {
                return OperationResult<TemporarySaseUser>
                    .Fail("UserId não retornado pelo SASE.");
            }

            var userId = result.UserId;

            foreach (var groupId in accessGroups)
            {
                var add = await _sase.AddUserToGroup(groupId, userId);

                if (!add.Success)
                {
                    return OperationResult<TemporarySaseUser>
                        .Fail($"Erro ao adicionar usuário ao grupo no SASE: {add.Error}");
                }
            }

            user.ID_USUARIO_PERIMETER = result.UserId!;
            user.DS_PERFIL_SASE = "User"; // criado pelo SAM sempre como Member/User

            await _store.Add(user);

            return OperationResult<TemporarySaseUser>.Ok(user);
        }

        public async Task<List<TemporarySaseUser>> List()
            => await _store.GetAll();

        public const int ObservacaoMaxLength = 500;

        public async Task<OperationResult> Remove(Guid id, string? motivo = null, string? observacao = null)
        {
            observacao = string.IsNullOrWhiteSpace(observacao) ? null : observacao.Trim();

            if (observacao?.Length > ObservacaoMaxLength)
                return OperationResult.Fail($"Observação excede o limite de {ObservacaoMaxLength} caracteres.");

            var users = await _store.GetAll();

            var user = users.FirstOrDefault(x => x.ID_USUARIO_SASE == id);
            if (user == null)
                return OperationResult.Fail("Usuário não encontrado.");

            if (user.ST_USUARIO == UserStatus.Removed)
                return OperationResult.Ok();

            // A API do SASE recusa exclusão de Admin — não tenta, não marca Erro
            if (user.IsAdmin)
                return OperationResult.Fail("Usuários Admin não podem ser removidos pelo sistema.");

            // O que já aconteceu fora do banco, para o registro não perder nada se a gravação falhar
            string? saiuDoSase = null, erroGrupo = null;
            var textoObservacao = AuditoriaTexto.Campo("Observação", observacao);

            try
            {
                // 1) grupo do Entra → 2) Harmony. Falha no grupo já fica no log como erro e não impede
                // a remoção do Harmony: a reconciliação do SyncWorker corrige depois.
                var grupo = await RemoverDoGrupoSeLivre(user.DS_EMAIL, user.ID_USUARIO_SASE, Origem);
                erroGrupo = grupo.Falhou ? $"Não saiu do {GrupoEntra}: {grupo.Error}" : null;

                var result = await _sase.DeleteUser(user.ID_USUARIO_PERIMETER!);
                saiuDoSase = result.Success ? "Conta já removida do SASE" : null;

                user.DH_TENTATIVA_REMOCAO = DateTime.UtcNow;

                if (result.Success)
                {
                    user.ST_USUARIO = UserStatus.Removed;
                    user.DS_ERRO = null;
                    user.DS_MOTIVO_REMOCAO = motivo;
                    user.DS_OBSERVACAO_REMOCAO = observacao;
                }
                else
                {
                    user.ST_USUARIO = UserStatus.Error;
                    user.DS_ERRO = result.Error;
                }

                await _store.Update(user);

                await Auditar(AuditoriaAcao.Remocao, user, result.Success, AuditoriaTexto.Juntar(
                    result.Success ? null : $"Erro: {result.Error}",
                    motivo, textoObservacao, erroGrupo));

                return result.Success
                    ? OperationResult.Ok()
                    : OperationResult.Fail(result.Error ?? "Erro ao remover usuário.");
            }
            catch (Exception ex)
            {
                await AuditarExcecao(AuditoriaAcao.Remocao, user, ex, saiuDoSase, motivo, textoObservacao, erroGrupo);
                throw;
            }
        }

        public async Task<OperationResult> UpdateGroups(string email, List<string> newGroups)
        {
            var users = await _store.GetAll();

            var user = users.FirstOrDefault(u =>
                u.DS_EMAIL.Equals(email, StringComparison.OrdinalIgnoreCase) &&
                u.ST_USUARIO == UserStatus.Active);

            if (user == null)
                return OperationResult.Fail("Usuário não encontrado.");

            var current = user.DS_GRUPO_ACESSO ?? [];

            var toAdd = newGroups.Except(current).ToList();
            var toRemove = current.Except(newGroups).ToList();

            // Erro do SASE em um grupo não interrompe a edição, mas fica registrado na auditoria
            var erros = new List<(string Operacao, string Grupo, string? Erro)>();

            try
            {
                foreach (var g in toAdd)
                {
                    var add = await _sase.AddUserToGroup(g, user.ID_USUARIO_PERIMETER!);
                    if (!add.Success)
                        erros.Add(("incluir em", g, add.Error));
                }

                foreach (var g in toRemove)
                {
                    var remove = await _sase.RemoveUserFromGroup(g, user.ID_USUARIO_PERIMETER!);
                    if (!remove.Success)
                        erros.Add(("retirar de", g, remove.Error));
                }

                user.DS_GRUPO_ACESSO = newGroups;

                await _store.Update(user);
            }
            catch (Exception ex)
            {
                await AuditarExcecao(AuditoriaAcao.Grupos, user, ex, await Detalhe());
                throw;
            }

            if (toAdd.Count > 0 || toRemove.Count > 0)
                await Auditar(AuditoriaAcao.Grupos, user, erros.Count == 0, await Detalhe());

            async Task<string?> Detalhe()
            {
                var nomes = await NomesDosGrupos();
                return AuditoriaTexto.Juntar(
                    [AuditoriaTexto.Grupos(toAdd, toRemove, nomes),
                     .. erros.Select(e => $"Erro ao {e.Operacao} {AuditoriaTexto.Nome(e.Grupo, nomes)}: {e.Erro}")]);
            }

            return OperationResult.Ok();
        }

        public async Task<OperationResult<TemporarySaseUser>> ImportExistingUser(
            string email, string? name, string? lastName, int durationDays,
            List<string> accessGroups, string saseUserId, List<string> alreadyInGroups, string? chamado = null,
            string? chefia1 = null, string? chefia2 = null)
        {
            email = email.Trim().ToLowerInvariant();

            var chefias = NormalizeChefias(chefia1, chefia2, email);
            if (!chefias.Ok)
                return OperationResult<TemporarySaseUser>.Fail(chefias.Error!);

            var users = await _store.GetAll();

            var alreadyActive = users.Any(u =>
                u.DS_EMAIL.Equals(email, StringComparison.OrdinalIgnoreCase) &&
                u.ST_USUARIO == UserStatus.Active);

            if (alreadyActive)
                return OperationResult<TemporarySaseUser>
                    .Fail("Já existe um usuário ativo com este e-mail no sistema.");

            var saseUser = await _sase.GetUserByEmailAsync(email);

            var groupsToTrack = alreadyInGroups
                    .Where(g => !string.IsNullOrWhiteSpace(g) && g != "All Users")
                    .Distinct()
                    .ToList();

            var user = new TemporarySaseUser
            {
                ID_USUARIO_SASE = Guid.NewGuid(),
                DS_EMAIL = email,
                NM_USUARIO = name,
                NM_SOBRENOME = lastName,
                DH_CRIACAO = DateTime.UtcNow,
                DH_EXPIRACAO = DateTime.UtcNow.AddDays(durationDays),
                ST_USUARIO = UserStatus.Active,
                ID_USUARIO_PERIMETER = saseUserId,
                DS_GRUPO_ACESSO = groupsToTrack,
                DS_CHAMADO = chamado,
                DS_PERFIL_SASE = saseUser?.Perfil,
                DS_EMAIL_CHEFIA_1 = chefias.Chefia1,
                DS_EMAIL_CHEFIA_2 = chefias.Chefia2
            };

            // Já existe no Harmony: só falta o grupo do Entra para conseguir logar
            return await AuditarConcessao(AuditoriaAcao.Importacao, user, async () =>
            {
                var grupo = await _group.AdicionarAsync(email, Origem);
                if (grupo.Falhou)
                    return OperationResult<TemporarySaseUser>.Fail($"Erro ao adicionar ao {GrupoEntra}: {grupo.Error}");

                await _store.Add(user);

                return OperationResult<TemporarySaseUser>.Ok(user);
            });
        }

        public async Task<OperationResult> UpdateExpiration(
            Guid id, int durationDays, string? chamado = null, string? chefia1 = null, string? chefia2 = null)
        {
            var user = await _store.GetById(id);

            if (user == null)
                return OperationResult.Fail("Usuário não encontrado.");

            if (user.ST_USUARIO != UserStatus.Active)
                return OperationResult.Fail("Apenas usuários ativos podem ter o prazo alterado.");

            var chefias = NormalizeChefias(chefia1, chefia2, user.DS_EMAIL);
            if (!chefias.Ok)
                return OperationResult.Fail(chefias.Error!);

            var antes = DadosAuditados.De(user);

            user.DH_EXPIRACAO = DateTime.UtcNow.AddDays(durationDays);
            user.DS_CHAMADO = chamado;
            user.DS_EMAIL_CHEFIA_1 = chefias.Chefia1;
            user.DS_EMAIL_CHEFIA_2 = chefias.Chefia2;

            try
            {
                await _store.Update(user);
            }
            catch (Exception ex)
            {
                await AuditarExcecao(AuditoriaAcao.Dados, user, ex);
                throw;
            }

            if (AuditoriaTexto.Dados(antes, DadosAuditados.De(user)) is { } mudancas)
                await Auditar(AuditoriaAcao.Dados, user, true, mudancas);

            return OperationResult.Ok();
        }

        // Mesma regra da tela de criação: letras sem acento, espaço, apóstrofo e hífen
        private static readonly System.Text.RegularExpressions.Regex NomeValido =
            new(@"^[A-Za-z '\-]+$", System.Text.RegularExpressions.RegexOptions.Compiled);

        public async Task<OperationResult<TemporarySaseUser>> Reactivate(
            Guid id, int durationDays, string? name = null, string? lastName = null,
            List<string>? accessGroups = null)
        {
            var user = await _store.GetById(id);

            if (user == null)
                return OperationResult<TemporarySaseUser>.Fail("Usuário não encontrado.");

            if (user.ST_USUARIO == UserStatus.Active)
                return OperationResult<TemporarySaseUser>.Fail("Usuário já está ativo.");

            // Nome/sobrenome corrigidos no modal de reativação (opcional)
            if (name is not null || lastName is not null)
            {
                var nome = (name ?? "").Trim();
                var sobrenome = string.IsNullOrWhiteSpace(lastName) ? null : lastName.Trim();

                if (nome.Length == 0)
                    return OperationResult<TemporarySaseUser>.Fail("Nome é obrigatório.");

                if (nome.Length > 100 || sobrenome?.Length > 100)
                    return OperationResult<TemporarySaseUser>.Fail("Nome ou sobrenome excede 100 caracteres.");

                if (!NomeValido.IsMatch(nome) || (sobrenome is not null && !NomeValido.IsMatch(sobrenome)))
                    return OperationResult<TemporarySaseUser>.Fail(
                        "Nome e sobrenome devem conter apenas letras sem acento, espaços, apóstrofos ou hífens.");

                // Só é gravado no banco se a reativação no SASE der certo (Update no final)
                user.NM_USUARIO = nome;
                user.NM_SOBRENOME = sobrenome;
            }

            // Grupos escolhidos no modal (null = mantém os grupos anteriores)
            if (accessGroups is not null)
            {
                user.DS_GRUPO_ACESSO = accessGroups
                    .Where(g => !string.IsNullOrWhiteSpace(g) && g != "All Users")
                    .Select(g => g.Trim())
                    .Distinct()
                    .ToList();
            }

            // Garante que não existe outro registro ativo com o mesmo email
            var users = await _store.GetAll();
            var conflito = users.Any(u =>
                u.ID_USUARIO_SASE != id &&
                u.DS_EMAIL.Equals(user.DS_EMAIL, StringComparison.OrdinalIgnoreCase) &&
                u.ST_USUARIO == UserStatus.Active);

            if (conflito)
                return OperationResult<TemporarySaseUser>.Fail(
                    "Já existe um usuário ativo com este e-mail. Remova-o antes de reativar este registro.");

            return await AuditarConcessao(AuditoriaAcao.Reativacao, user,
                () => ConcederComGrupoEntra(user, () => ReativarNoSase(user, durationDays)));
        }

        private async Task<OperationResult<TemporarySaseUser>> ReativarNoSase(TemporarySaseUser user, int durationDays)
        {
            var request = BuildSaseRequest(user);
            var result = await _sase.CreateUser(request);

            if (result.AlreadyExists)
            {
                var lookup = await _sase.LookupUserByEmailAsync(user.DS_EMAIL);
                if (lookup.Status != SaseLookupStatus.Active)
                {
                    _logger.LogWarning("Reativação de {Email} bloqueada: SASE diz que já existe, busca retornou {Status}",
                        user.DS_EMAIL, lookup.Status);
                    return OperationResult<TemporarySaseUser>.Fail(SaseConflito.Mensagem(lookup, user.DS_EMAIL));
                }

                return OperationResult<TemporarySaseUser>.Fail(
                    "O usuário já existe no SASE. Para reativá-lo no sistema, acesse 'Novo usuário', informe o e-mail dele e confirme a importação quando solicitado.");
            }
            else if (!result.Success)
            {
                return OperationResult<TemporarySaseUser>.Fail($"Erro ao recriar usuário no SASE: {result.Error}");
            }
            else
            {
                user.ID_USUARIO_PERIMETER = result.UserId!;
            }

            // Readiciona nos grupos
            foreach (var groupId in user.DS_GRUPO_ACESSO ?? [])
            {
                var add = await _sase.AddUserToGroup(groupId, user.ID_USUARIO_PERIMETER);
                if (!add.Success)
                    return OperationResult<TemporarySaseUser>.Fail($"Usuário recriado no SASE, mas erro ao adicionar ao grupo: {add.Error}");
            }

            user.ST_USUARIO = UserStatus.Active;
            user.DH_EXPIRACAO = DateTime.UtcNow.AddDays(durationDays);
            user.DS_ERRO = null;
            user.DH_TENTATIVA_REMOCAO = null;
            user.DH_CRIACAO = DateTime.UtcNow;
            user.DS_MOTIVO_REMOCAO = null;
            user.DS_OBSERVACAO_REMOCAO = null;
            user.DS_PERFIL_SASE = "User"; // recriado pelo SAM sempre como Member

            await _store.Update(user);

            return OperationResult<TemporarySaseUser>.Ok(user);
        }

        public async Task<BatchOperationResult> CreateBatch(
            List<(string Email, string? Name, string? LastName)> users,
            int durationDays, List<string> accessGroups, string? chamado = null,
            string? chefia1 = null, string? chefia2 = null)
        {
            var results = new List<BatchUserResult>();

            foreach (var (email, name, lastName) in users)
            {
                var create = await Create(email, name, lastName, durationDays, accessGroups, chamado, chefia1, chefia2);

                if (create.Success)
                {
                    results.Add(new BatchUserResult { Email = email, Success = true });
                }
                else if (create.UserAlreadyExistsInSase)
                {
                    const string recusa = "Usuário já existe no SASE. Use a criação individual para importá-lo.";
                    await _auditor.RegistrarAsync(new AuditoriaEvento(
                        AuditoriaAcao.Criacao, email, null, false, recusa, AuditoriaOrigem.Expiracao));
                    results.Add(new BatchUserResult { Email = email, Success = false, Error = recusa });
                }
                else
                {
                    results.Add(new BatchUserResult
                    {
                        Email = email,
                        Success = false,
                        Error = create.Error
                    });
                }
            }

            return new BatchOperationResult { Results = results };
        }

        public static SaseCreateUserRequest BuildSaseRequest(TemporarySaseUser user)
        {

            var isGov = IsGovEmail(user.DS_EMAIL);

            return new SaseCreateUserRequest
            {
                IdpType = isGov ? "azureAD" : "database",
                EmailVerified = isGov,
                Email = user.DS_EMAIL,
                ProfileData = new SaseProfileData
                {
                    FirstName = user.NM_USUARIO,
                    LastName = user.NM_SOBRENOME ?? "",
                    RoleName = "Member"
                }
            };
        }

        private static bool IsGovEmail(string email)
        {
            var at = email.LastIndexOf('@');
            if (at < 0)
                return false;

            var domain = email[(at + 1)..].Trim();

            return AzureDomains.Contains(domain);
        }
    }
}