using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;
using Microsoft.Identity.Web.UI;
using SaseAccessManager.Auth;
using SaseAccessManager.Notifications;
using SaseAccessManager.Notifications.Email;
using SaseAccessManager.Cache;
using SaseAccessManager.Data;
using SaseAccessManager.Logging;
using SaseAccessManager.Monitoring;
using SaseAccessManager.Options;
using SaseAccessManager.Services;
using SaseAccessManager.Worker;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;

var builder = WebApplication.CreateBuilder(args);

// Padrões sem segredo que vêm com o deploy; o appsettings.json do servidor e as variáveis de ambiente vencem
SaseAccessManager.Helper.AppSettingsDefaults.Add(builder.Configuration);

builder.Logging.ClearProviders();

var logStore = new InMemoryLogStore(500);
builder.Services.AddSingleton(logStore);
builder.Logging.AddProvider(new InMemoryLoggerProvider(logStore));

builder.Logging.AddSimpleConsole(options =>
{
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
    options.SingleLine = true;
});

builder.Services.Configure<SaseOptions>(
    builder.Configuration.GetSection("Sase"));

builder.Services.AddHttpClient<ISaseClient, HttpSaseClient>((sp, client) =>
{
    var opt = sp.GetRequiredService<IOptions<SaseOptions>>().Value;

    client.BaseAddress = new Uri(opt.BaseUrl);

    client.DefaultRequestHeaders.Accept.Add(
        new MediaTypeWithQualityHeaderValue("application/json"));
});

builder.Services.AddHttpClient<ISaseAuthProvider, SaseAuthProvider>((sp, client) =>
{
    var opt = sp.GetRequiredService<IOptions<SaseOptions>>().Value;
    client.BaseAddress = new Uri(opt.AuthUrl);
});

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddSingleton<ISaseGroupCache, SaseGroupCache>();
builder.Services.AddScoped<UserService>();


builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddScoped<PostgresUserStore>();
builder.Services.AddScoped<IAvisoStore, PostgresAvisoStore>();

// Auditoria: quem fez cada operação (tabela S_AUDITORIA, script 10)
builder.Services.AddSingleton<IAuditoriaStore, AuditoriaStore>();
builder.Services.AddSingleton<IAuditor, Auditor>();
builder.Services.AddSingleton<AuditoriaConsulta>();

builder.Services.Configure<NotificacaoOptions>(builder.Configuration.GetSection(NotificacaoOptions.Section));
builder.Services.AddSingleton<RenewalTokenService>();

builder.Services.AddSingleton<IGraphTokenProvider, GraphTokenProvider>();
builder.Services.AddHttpClient<GraphEmailSender>();
#if DEBUG
// Local: nenhum e-mail chega ao destinatário real; tudo vai para Notificacao:RedirecionarPara
builder.Services.AddTransient<IEmailSender>(sp => new RedirectingEmailSender(
    sp.GetRequiredService<GraphEmailSender>(),
    sp.GetRequiredService<IOptions<NotificacaoOptions>>()));
#else
builder.Services.AddTransient<IEmailSender>(sp => sp.GetRequiredService<GraphEmailSender>());
#endif

builder.Services.AddScoped<SaseSyncService>();

// Grupo "Allow Sase VPN" do Entra ID (app SAM-Graph). Com EntraGroup:Enabled = false nada muda.
builder.Services.AddHttpContextAccessor();
builder.Services.Configure<EntraGroupOptions>(builder.Configuration.GetSection(EntraGroupOptions.Section));
builder.Services.AddSingleton<IEntraGroupTokenProvider, EntraGroupTokenProvider>();
builder.Services.AddHttpClient<IEntraGroupService, EntraGroupService>();
builder.Services.AddScoped<EntraGroupReconciler>();

builder.Services.AddHostedService<ExpirationWorker>();
builder.Services.AddHostedService<SyncWorker>();

builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<RenewalService>();
builder.Services.AddHostedService<NotificationWorker>();

// Resumo diário da movimentação no canal do Teams (Workflow webhook)
builder.Services.Configure<MonitoramentoOptions>(builder.Configuration.GetSection(MonitoramentoOptions.Section));
builder.Services.AddHttpClient<TeamsWebhookSender>();
builder.Services.AddHostedService<MonitoramentoWorker>();

// Último uso do SASE (agent pelo SyncWorker; Microsoft pelos logs de entrada do app SASE)
builder.Services.Configure<UltimoUsoOptions>(builder.Configuration.GetSection(UltimoUsoOptions.Section));
builder.Services.AddHttpClient<EntraSignInCollector>();
builder.Services.AddHostedService<UltimoUsoWorker>();

#if !DEBUG
builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"));

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = options.DefaultPolicy;
});
#endif

#if DEBUG
builder.Services.AddRazorPages();
#else
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/");
    // Página de renovação pela chefia: anônima, protegida só pelo token assinado
    options.Conventions.AllowAnonymousToFolder("/Renovacao");
})
    .AddMicrosoftIdentityUI();
#endif

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
});

builder.Services.AddControllersWithViews(options =>
{
    options.SuppressAsyncSuffixInActionNames = true;
});

#if !DEBUG
builder.Services.Configure<CookiePolicyOptions>(options =>
{
    options.Secure = CookieSecurePolicy.Always;
    options.MinimumSameSitePolicy = SameSiteMode.None;
});
#endif

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});

builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

var app = builder.Build();

// Configuração do grupo do Entra que vale de fato (appsettings ou variáveis de ambiente), visível no modal Logs
{
    var grupo = app.Services.GetRequiredService<IOptions<EntraGroupOptions>>().Value;
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SaseAccessManager.EntraGroup").LogInformation(
        "Grupo Entra: Enabled = {Enabled}, DryRun = {DryRun}, segredo configurado = {Segredo}, segredo vence em {Vence}.",
        grupo.Enabled, grupo.DryRun,
        EntraGroupOptions.IsUnset(grupo.ClientSecret) ? "não" : "sim",
        grupo.SecretExpiresOn?.ToString("dd/MM/yyyy") ?? "(não informado)");

    var monitoramento = app.Services.GetRequiredService<IOptions<MonitoramentoOptions>>().Value;
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SaseAccessManager.Monitoramento").LogInformation(
        "Monitoramento: Habilitado = {Habilitado}, hora = {Hora}, webhook configurado = {Webhook}.",
        monitoramento.Habilitado, monitoramento.HoraExecucao,
        MonitoramentoOptions.IsUnset(monitoramento.WebhookUrl) ? "não" : "sim");

    var ultimoUso = app.Services.GetRequiredService<IOptions<UltimoUsoOptions>>().Value;
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SaseAccessManager.UltimoUso").LogInformation(
        "Último uso: coleta Entra = {Coleta}, app SASE configurado = {App}, dias de inatividade = {Dias}.",
        ultimoUso.Habilitado ? "sim" : "não",
        UltimoUsoOptions.IsUnset(ultimoUso.SaseAppId) ? "não" : "sim",
        ultimoUso.DiasInatividade);
}

app.UseForwardedHeaders();

app.UseResponseCompression();

app.Use(async (context, next) =>
{
    context.Response.Headers.Remove("Server");
    context.Response.Headers.Remove("X-Powered-By");
    await next();
});

app.Use(async (context, next) =>
{
    var nonceBytes = RandomNumberGenerator.GetBytes(16);
    var nonce = Convert.ToBase64String(nonceBytes);

    context.Items["CSP-Nonce"] = nonce;

    context.Response.Headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains; preload";
    context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";

    context.Response.Headers["Content-Security-Policy"] =
        $"default-src 'none'; " +
        $"script-src 'nonce-{nonce}' 'strict-dynamic'; " +
        $"style-src 'self'; " +
        $"font-src 'self'; " +
        $"img-src 'self' data:; " +
        $"connect-src 'self'; " +
        $"object-src 'none'; " +
        $"frame-ancestors 'none'; " +
        $"form-action 'self'; " +
        $"base-uri 'none'; " +
        $"frame-src 'self'; " +
        $"require-trusted-types-for 'script';";

    context.Response.Headers["Permissions-Policy"] =
        "usb=(), serial=(), hid=(), bluetooth=(), midi=(), magnetometer=(), gyroscope=(), accelerometer=()";

    context.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
    context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    context.Response.Headers["Cross-Origin-Embedder-Policy"] = "require-corp";

    await next();
});

app.MapGet("/", context =>
{
    context.Response.Redirect("/Users/Index");
    return Task.CompletedTask;
});

app.MapGet("/api/logs", (InMemoryLogStore store) =>
{
    var logs = store.GetAll()
        .OrderByDescending(l => l.Timestamp)
        .Select(l => new
        {
            time = l.Timestamp.ToString("dd/MM/yyyy HH:mm:ss"),
            level = l.Level.ToString(),
            category = l.Category.Split('.').LastOrDefault() ?? l.Category,
            message = l.Message
        });

    return Results.Ok(logs);
})
#if !DEBUG
.RequireAuthorization()
#endif
;

var auditoria = app.MapGroup("/api/auditoria");
#if !DEBUG
auditoria.RequireAuthorization();
#endif

auditoria.MapGet("", async (
    DateOnly? de, DateOnly? ate, string? acao, string? resultado, string? busca, int? pagina,
    AuditoriaConsulta consulta, CancellationToken ct) =>
        await consulta.ListarAsync(AuditoriaConsulta.Filtro(de, ate, acao, resultado, busca, pagina, DateTime.UtcNow), ct) is { } r
            ? Results.Ok(r)
            : AuditoriaIndisponivel());

auditoria.MapGet("/historico", async (string email, AuditoriaConsulta consulta, CancellationToken ct) =>
    await consulta.HistoricoAsync(email, ct) is { } itens
        ? Results.Ok(new { itens })
        : AuditoriaIndisponivel());

static IResult AuditoriaIndisponivel() =>
    Results.Json(new { erro = "Auditoria indisponível." }, statusCode: StatusCodes.Status503ServiceUnavailable);

#if DEBUG
app.UseSwagger();
app.UseSwaggerUI();
#endif

#if !DEBUG
app.UseHttpsRedirection();
#endif

app.UseStaticFiles();

app.UseCookiePolicy();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.MapRazorPages();

app.Run();