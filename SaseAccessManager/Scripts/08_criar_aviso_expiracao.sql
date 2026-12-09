-- ============================================================
-- Script 8 – Tabelas de aviso de expiração às chefias e links de renovação
-- Executar como owner: psql -U sase_access -d sase_manager -f 08_criar_aviso_expiracao.sql
-- ============================================================

BEGIN;

-- 1. CREATE TABLE
CREATE TABLE S_AVISO_EXPIRACAO (
    ID_AVISO_EXPIRACAO         UUID                     NOT NULL,
    ID_USUARIO_SASE            UUID                     NOT NULL,
    DH_EXPIRACAO_REFERENCIA    TIMESTAMP WITH TIME ZONE NOT NULL,
    DH_ENVIO_AVISO_USUARIO     TIMESTAMP WITH TIME ZONE,
    DH_ENVIO_LEMBRETE_USUARIO  TIMESTAMP WITH TIME ZONE,
    DH_RENOVACAO               TIMESTAMP WITH TIME ZONE,
    DS_EMAIL_RENOVADOR         VARCHAR(254),
    NR_DIAS_RENOVACAO          INTEGER
);

CREATE TABLE S_LINK_RENOVACAO (
    ID_LINK_RENOVACAO   UUID                     NOT NULL,
    ID_AVISO_EXPIRACAO  UUID                     NOT NULL,
    DS_EMAIL_CHEFIA     VARCHAR(254)             NOT NULL,
    DH_CRIACAO          TIMESTAMP WITH TIME ZONE NOT NULL,
    DH_ENVIO_AVISO      TIMESTAMP WITH TIME ZONE,
    DH_ENVIO_LEMBRETE   TIMESTAMP WITH TIME ZONE
);

-- 2. ALTER TABLE – PK, UNIQUE, FK
ALTER TABLE S_AVISO_EXPIRACAO
    ADD CONSTRAINT PK_S_AVISO_EXPIRACAO PRIMARY KEY (ID_AVISO_EXPIRACAO);

ALTER TABLE S_AVISO_EXPIRACAO
    ADD CONSTRAINT UK_S_AVISO_EXPIRACAO_USUARIO_REF UNIQUE (ID_USUARIO_SASE, DH_EXPIRACAO_REFERENCIA);

ALTER TABLE S_AVISO_EXPIRACAO
    ADD CONSTRAINT FK_S_AVISO_EXPIRACAO_USUARIO FOREIGN KEY (ID_USUARIO_SASE)
        REFERENCES S_USUARIO_SASE (ID_USUARIO_SASE) ON DELETE CASCADE;

ALTER TABLE S_LINK_RENOVACAO
    ADD CONSTRAINT PK_S_LINK_RENOVACAO PRIMARY KEY (ID_LINK_RENOVACAO);

ALTER TABLE S_LINK_RENOVACAO
    ADD CONSTRAINT UK_S_LINK_RENOVACAO_AVISO_CHEFIA UNIQUE (ID_AVISO_EXPIRACAO, DS_EMAIL_CHEFIA);

ALTER TABLE S_LINK_RENOVACAO
    ADD CONSTRAINT FK_S_LINK_RENOVACAO_AVISO FOREIGN KEY (ID_AVISO_EXPIRACAO)
        REFERENCES S_AVISO_EXPIRACAO (ID_AVISO_EXPIRACAO) ON DELETE CASCADE;

-- 3. CREATE INDEX (as UNIQUE acima já indexam as buscas por usuário e por aviso)

-- 4. COMMENT ON TABLE / COLUMN
COMMENT ON TABLE S_AVISO_EXPIRACAO
    IS 'Tabela de sistema do SaseAccessManager. Um registro por ciclo de aviso de expiração (usuário + data de expiração vigente).';

COMMENT ON COLUMN S_AVISO_EXPIRACAO.ID_AVISO_EXPIRACAO
    IS 'Identificador único do ciclo de aviso (GUID gerado pela aplicação)';
COMMENT ON COLUMN S_AVISO_EXPIRACAO.ID_USUARIO_SASE
    IS 'Usuário avisado (FK para S_USUARIO_SASE)';
COMMENT ON COLUMN S_AVISO_EXPIRACAO.DH_EXPIRACAO_REFERENCIA
    IS 'Data de expiração vigente quando o ciclo foi criado; se a expiração do usuário mudar, os links deste ciclo deixam de valer';
COMMENT ON COLUMN S_AVISO_EXPIRACAO.DH_ENVIO_AVISO_USUARIO
    IS 'Data e hora do envio do aviso informativo (15 dias) ao próprio usuário';
COMMENT ON COLUMN S_AVISO_EXPIRACAO.DH_ENVIO_LEMBRETE_USUARIO
    IS 'Data e hora do envio do lembrete informativo (3 dias) ao próprio usuário';
COMMENT ON COLUMN S_AVISO_EXPIRACAO.DH_RENOVACAO
    IS 'Data e hora em que uma chefia renovou o acesso (preenchido = ciclo encerrado, links não valem mais)';
COMMENT ON COLUMN S_AVISO_EXPIRACAO.DS_EMAIL_RENOVADOR
    IS 'E-mail da chefia que renovou o acesso';
COMMENT ON COLUMN S_AVISO_EXPIRACAO.NR_DIAS_RENOVACAO
    IS 'Quantidade de dias concedidos na renovação';

COMMENT ON TABLE S_LINK_RENOVACAO
    IS 'Tabela de sistema do SaseAccessManager. Um link de renovação por chefia em cada ciclo de aviso.';

COMMENT ON COLUMN S_LINK_RENOVACAO.ID_LINK_RENOVACAO
    IS 'Identificador único do link (vai assinado no token da URL de renovação)';
COMMENT ON COLUMN S_LINK_RENOVACAO.ID_AVISO_EXPIRACAO
    IS 'Ciclo de aviso ao qual o link pertence (FK para S_AVISO_EXPIRACAO)';
COMMENT ON COLUMN S_LINK_RENOVACAO.DS_EMAIL_CHEFIA
    IS 'E-mail da chefia para quem o link foi gerado (normalizado em minúsculas)';
COMMENT ON COLUMN S_LINK_RENOVACAO.DH_CRIACAO
    IS 'Data e hora de criação do link';
COMMENT ON COLUMN S_LINK_RENOVACAO.DH_ENVIO_AVISO
    IS 'Data e hora do envio do aviso (15 dias) a esta chefia';
COMMENT ON COLUMN S_LINK_RENOVACAO.DH_ENVIO_LEMBRETE
    IS 'Data e hora do envio do lembrete (3 dias) a esta chefia';

-- 5. GRANT
GRANT SELECT, INSERT, UPDATE, DELETE ON S_AVISO_EXPIRACAO TO R_SASE_ACCESS_ADM;
GRANT SELECT, INSERT, UPDATE, DELETE ON S_AVISO_EXPIRACAO TO R_SASE_ACCESS_APL;
GRANT SELECT, INSERT, UPDATE, DELETE ON S_LINK_RENOVACAO TO R_SASE_ACCESS_ADM;
GRANT SELECT, INSERT, UPDATE, DELETE ON S_LINK_RENOVACAO TO R_SASE_ACCESS_APL;

COMMIT;
