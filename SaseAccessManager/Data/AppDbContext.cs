using Microsoft.EntityFrameworkCore;
using SaseAccessManager.Models;

namespace SaseAccessManager.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public DbSet<TemporarySaseUser> S_USUARIO_SASE { get; set; }
        public DbSet<AvisoExpiracao> S_AVISO_EXPIRACAO { get; set; }
        public DbSet<LinkRenovacao> S_LINK_RENOVACAO { get; set; }
        public DbSet<Auditoria> S_AUDITORIA { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TemporarySaseUser>(entity =>
            {
                entity.ToTable("s_usuario_sase");

                entity.HasKey(e => e.ID_USUARIO_SASE);

                entity.Property(e => e.ID_USUARIO_SASE).HasColumnName("id_usuario_sase").HasColumnType("uuid");
                entity.Property(e => e.DS_EMAIL).HasColumnName("ds_email").HasMaxLength(254).IsRequired();
                entity.Property(e => e.NM_USUARIO).HasColumnName("nm_usuario").HasMaxLength(100).IsRequired();
                entity.Property(e => e.NM_SOBRENOME).HasColumnName("nm_sobrenome").HasMaxLength(100);
                entity.Property(e => e.DH_CRIACAO).HasColumnName("dh_criacao");
                entity.Property(e => e.DH_EXPIRACAO).HasColumnName("dh_expiracao");
                entity.Property(e => e.ST_USUARIO).HasColumnName("st_usuario").HasMaxLength(20).HasConversion<string>();
                entity.Property(e => e.ID_USUARIO_PERIMETER).HasColumnName("id_usuario_perimeter").HasMaxLength(50);
                entity.Property(e => e.DH_TENTATIVA_REMOCAO).HasColumnName("dh_tentativa_remocao");
                entity.Property(e => e.DS_ERRO).HasColumnName("ds_erro");
                entity.Property(e => e.DS_GRUPO_ACESSO).HasColumnName("ds_grupo_acesso").HasColumnType("jsonb");
                entity.Property(e => e.DS_CHAMADO).HasColumnName("ds_chamado").HasColumnType("text");
                entity.Property(e => e.DS_MOTIVO_REMOCAO).HasColumnName("ds_motivo_remocao").HasColumnType("text");
                entity.Property(e => e.DS_OBSERVACAO_REMOCAO).HasColumnName("ds_observacao_remocao").HasMaxLength(500);
                entity.Property(e => e.DS_PERFIL_SASE).HasColumnName("ds_perfil_sase").HasMaxLength(50);
                entity.Property(e => e.DS_EMAIL_CHEFIA_1).HasColumnName("ds_email_chefia_1").HasMaxLength(254);
                entity.Property(e => e.DS_EMAIL_CHEFIA_2).HasColumnName("ds_email_chefia_2").HasMaxLength(254);
                entity.Property(e => e.DH_ULTIMO_LOGIN_AGENT).HasColumnName("dh_ultimo_login_agent");
                entity.Property(e => e.DH_ULTIMO_LOGIN_ENTRA).HasColumnName("dh_ultimo_login_entra");

                entity.Ignore(e => e.IsAdmin);
            });

            modelBuilder.Entity<AvisoExpiracao>(entity =>
            {
                entity.ToTable("s_aviso_expiracao");

                entity.HasKey(e => e.ID_AVISO_EXPIRACAO);

                entity.Property(e => e.ID_AVISO_EXPIRACAO).HasColumnName("id_aviso_expiracao").HasColumnType("uuid");
                entity.Property(e => e.ID_USUARIO_SASE).HasColumnName("id_usuario_sase").HasColumnType("uuid");
                entity.Property(e => e.DH_EXPIRACAO_REFERENCIA).HasColumnName("dh_expiracao_referencia");
                entity.Property(e => e.DH_ENVIO_AVISO_USUARIO).HasColumnName("dh_envio_aviso_usuario");
                entity.Property(e => e.DH_ENVIO_LEMBRETE_USUARIO).HasColumnName("dh_envio_lembrete_usuario");
                entity.Property(e => e.DH_RENOVACAO).HasColumnName("dh_renovacao");
                entity.Property(e => e.DS_EMAIL_RENOVADOR).HasColumnName("ds_email_renovador").HasMaxLength(254);
                entity.Property(e => e.NR_DIAS_RENOVACAO).HasColumnName("nr_dias_renovacao");

                entity.HasIndex(e => new { e.ID_USUARIO_SASE, e.DH_EXPIRACAO_REFERENCIA }).IsUnique();
            });

            modelBuilder.Entity<LinkRenovacao>(entity =>
            {
                entity.ToTable("s_link_renovacao");

                entity.HasKey(e => e.ID_LINK_RENOVACAO);

                entity.Property(e => e.ID_LINK_RENOVACAO).HasColumnName("id_link_renovacao").HasColumnType("uuid");
                entity.Property(e => e.ID_AVISO_EXPIRACAO).HasColumnName("id_aviso_expiracao").HasColumnType("uuid");
                entity.Property(e => e.DS_EMAIL_CHEFIA).HasColumnName("ds_email_chefia").HasMaxLength(254).IsRequired();
                entity.Property(e => e.DH_CRIACAO).HasColumnName("dh_criacao");
                entity.Property(e => e.DH_ENVIO_AVISO).HasColumnName("dh_envio_aviso");
                entity.Property(e => e.DH_ENVIO_LEMBRETE).HasColumnName("dh_envio_lembrete");

                entity.HasIndex(e => new { e.ID_AVISO_EXPIRACAO, e.DS_EMAIL_CHEFIA }).IsUnique();
            });

            modelBuilder.Entity<Auditoria>(entity =>
            {
                entity.ToTable("s_auditoria");

                entity.HasKey(e => e.ID_AUDITORIA);

                entity.Property(e => e.ID_AUDITORIA).HasColumnName("id_auditoria").HasColumnType("uuid").ValueGeneratedNever();
                entity.Property(e => e.DH_OPERACAO).HasColumnName("dh_operacao");
                entity.Property(e => e.TP_ACAO).HasColumnName("tp_acao").HasMaxLength(40).IsRequired();
                entity.Property(e => e.TP_ORIGEM).HasColumnName("tp_origem").HasMaxLength(20).IsRequired();
                entity.Property(e => e.NM_AUTOR).HasColumnName("nm_autor").HasMaxLength(200).IsRequired();
                entity.Property(e => e.DS_EMAIL_AUTOR).HasColumnName("ds_email_autor").HasMaxLength(254);
                entity.Property(e => e.DS_EMAIL_USUARIO).HasColumnName("ds_email_usuario").HasMaxLength(254).IsRequired();
                entity.Property(e => e.ID_USUARIO_SASE).HasColumnName("id_usuario_sase").HasColumnType("uuid");
                entity.Property(e => e.ST_SUCESSO).HasColumnName("st_sucesso");
                entity.Property(e => e.DS_DETALHE).HasColumnName("ds_detalhe").HasColumnType("text");

                entity.HasIndex(e => e.DH_OPERACAO);
                entity.HasIndex(e => new { e.DS_EMAIL_USUARIO, e.DH_OPERACAO });
            });
        }
    }
}