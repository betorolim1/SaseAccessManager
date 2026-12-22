-- ============================================================
-- Script 10 – Tabela de auditoria das operações do SAM
-- Executar como owner: psql -U sase_access -d sase_manager -f 10_criar_auditoria.sql
-- Rodar ANTES do deploy da versão com auditoria.
-- ============================================================

BEGIN;

-- 1. CREATE TABLE
CREATE TABLE S_AUDITORIA (
    ID_AUDITORIA      UUID                     NOT NULL,
    DH_OPERACAO       TIMESTAMP WITH TIME ZONE NOT NULL,
    TP_ACAO           VARCHAR(40)              NOT NULL,
    TP_ORIGEM         VARCHAR(20)              NOT NULL,
    NM_AUTOR          VARCHAR(200)             NOT NULL,
    DS_EMAIL_AUTOR    VARCHAR(254),
    DS_EMAIL_USUARIO  VARCHAR(254)             NOT NULL,
    ID_USUARIO_SASE   UUID,
    ST_SUCESSO        BOOLEAN                  NOT NULL,
    DS_DETALHE        TEXT
);

-- 2. ALTER TABLE – PK (sem FK para S_USUARIO_SASE: o histórico não depende do cadastro)
ALTER TABLE S_AUDITORIA
    ADD CONSTRAINT PK_S_AUDITORIA PRIMARY KEY (ID_AUDITORIA);

-- 3. CREATE INDEX
CREATE INDEX IX_S_AUDITORIA_OPERACAO ON S_AUDITORIA (DH_OPERACAO);
CREATE INDEX IX_S_AUDITORIA_USUARIO ON S_AUDITORIA (DS_EMAIL_USUARIO, DH_OPERACAO);

-- 4. COMMENT ON TABLE / COLUMN
COMMENT ON TABLE S_AUDITORIA
    IS 'Tabela de sistema do SaseAccessManager. Um registro por operação que muda o acesso de um usuário, inclusive automáticas e com falha.';

COMMENT ON COLUMN S_AUDITORIA.ID_AUDITORIA
    IS 'Identificador único do registro (GUID gerado pela aplicação)';
COMMENT ON COLUMN S_AUDITORIA.DH_OPERACAO
    IS 'Data e hora da operação';
COMMENT ON COLUMN S_AUDITORIA.TP_ACAO
    IS 'Ação: Criacao, Importacao, Grupos, Dados, Remocao, Reativacao, Renovacao, RemocaoSemCadastro, EntradaGrupoEntra ou SaidaGrupoEntra';
COMMENT ON COLUMN S_AUDITORIA.TP_ORIGEM
    IS 'De onde partiu a operação: Tela, Api, Chefia, Expiracao ou Sincronizacao';
COMMENT ON COLUMN S_AUDITORIA.NM_AUTOR
    IS 'Nome de quem fez a operação, e-mail da chefia ou "Sistema" nas operações automáticas';
COMMENT ON COLUMN S_AUDITORIA.DS_EMAIL_AUTOR
    IS 'E-mail de quem fez a operação, quando conhecido';
COMMENT ON COLUMN S_AUDITORIA.DS_EMAIL_USUARIO
    IS 'E-mail do usuário afetado, em minúsculas (na saída do grupo do Entra, o login Microsoft)';
COMMENT ON COLUMN S_AUDITORIA.ID_USUARIO_SASE
    IS 'Registro do usuário em S_USUARIO_SASE, quando houver (sem FK)';
COMMENT ON COLUMN S_AUDITORIA.ST_SUCESSO
    IS 'Verdadeiro se a operação deu certo; falso se foi recusada ou falhou';
COMMENT ON COLUMN S_AUDITORIA.DS_DETALHE
    IS 'Texto para leitura: motivo, valores antes e depois ou erro';

-- 5. GRANT (só leitura e inclusão para os papéis; o owner da tabela continua podendo alterar e apagar)
GRANT SELECT, INSERT ON S_AUDITORIA TO R_SASE_ACCESS_ADM;
GRANT SELECT, INSERT ON S_AUDITORIA TO R_SASE_ACCESS_APL;

COMMIT;
