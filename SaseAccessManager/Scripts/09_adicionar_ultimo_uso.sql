-- ============================================================
-- Script 9 – Adicionar colunas dh_ultimo_login_agent e dh_ultimo_login_entra na tabela s_usuario_sase
-- Executar como owner: psql -U sase_access -d sase_manager -f 09_adicionar_ultimo_uso.sql
-- Rodar ANTES de subir a versão do SAM que mostra a coluna "Último uso".
-- ============================================================

BEGIN;

ALTER TABLE s_usuario_sase
    ADD COLUMN dh_ultimo_login_agent TIMESTAMP WITH TIME ZONE NULL,
    ADD COLUMN dh_ultimo_login_entra TIMESTAMP WITH TIME ZONE NULL;

COMMENT ON COLUMN s_usuario_sase.dh_ultimo_login_agent IS 'Último login bem-sucedido pelo agent do Harmony SASE (lastVPNSuccessLoginAt), UTC';
COMMENT ON COLUMN s_usuario_sase.dh_ultimo_login_entra IS 'Último login bem-sucedido no app SASE pela Microsoft (logs de entrada do Entra), UTC';

COMMIT;
