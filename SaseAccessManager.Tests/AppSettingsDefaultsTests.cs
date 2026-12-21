using Microsoft.Extensions.Configuration;
using SaseAccessManager.Helper;

namespace SaseAccessManager.Tests;

public class AppSettingsDefaultsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sam-config-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string PastaDosTestes([System.Runtime.CompilerServices.CallerFilePath] string arquivo = "") =>
        Path.GetDirectoryName(arquivo)!;

    private void Escrever(string nome, string json) => File.WriteAllText(Path.Combine(_dir, nome), json);

    /// <summary>Mesma ordem do host: appsettings.json, depois variáveis (aqui em memória), e os padrões inseridos antes.</summary>
    private IConfiguration Montar(Dictionary<string, string?>? ambiente = null)
    {
        var builder = new ConfigurationBuilder()
            .SetBasePath(_dir)
            .AddJsonFile("appsettings.json", optional: true)
            .AddInMemoryCollection(ambiente ?? []);

        AppSettingsDefaults.Add(builder);
        return builder.Build();
    }

    [Fact]
    public void SecaoAusenteNoArquivoDoServidor_VemDosPadroes()
    {
        Escrever(AppSettingsDefaults.FileName, """
            // comentário explicando o arquivo
            { "EntraGroup": { "Enabled": true, "SecretExpiresOn": "2028-12-11" } }
            """);
        Escrever("appsettings.json", """{ "ConnectionStrings": { "DefaultConnection": "prod" } }""");

        var config = Montar();

        Assert.Equal("true", config["EntraGroup:Enabled"], ignoreCase: true);
        Assert.Equal("2028-12-11", config["EntraGroup:SecretExpiresOn"]);
        Assert.Equal("prod", config["ConnectionStrings:DefaultConnection"]);
    }

    [Fact]
    public void ArquivoDoServidor_VenceOsPadroes_ChavePorChave()
    {
        Escrever(AppSettingsDefaults.FileName, """{ "Notificacao": { "HoraExecucao": 8, "DiasAviso": 15 } }""");
        Escrever("appsettings.json", """{ "Notificacao": { "HoraExecucao": 13 } }""");

        var config = Montar();

        Assert.Equal("13", config["Notificacao:HoraExecucao"]);
        Assert.Equal("15", config["Notificacao:DiasAviso"]);
    }

    [Fact]
    public void VariavelDeAmbiente_VenceTudo()
    {
        Escrever(AppSettingsDefaults.FileName, """{ "EntraGroup": { "ClientSecret": "ENV", "DryRun": true } }""");
        Escrever("appsettings.json", "{}");

        var config = Montar(new() { ["EntraGroup:ClientSecret"] = "segredo", ["EntraGroup:DryRun"] = "false" });

        Assert.Equal("segredo", config["EntraGroup:ClientSecret"]);
        Assert.Equal("false", config["EntraGroup:DryRun"]);
    }

    [Fact]
    public void SemArquivoDePadroes_NaoQuebra()
    {
        Escrever("appsettings.json", """{ "RetentionDays": 90 }""");

        Assert.Equal("90", Montar()["RetentionDays"]);
    }

    [Fact]
    public void ArquivoDoProjeto_EJsonValidoComComentarios()
    {
        // O arquivo real do projeto precisa ser lido pelo provider de JSON (que aceita comentários)
        var real = Path.GetFullPath(Path.Combine(PastaDosTestes(), "..", "SaseAccessManager", AppSettingsDefaults.FileName));
        Assert.True(File.Exists(real), $"Arquivo não encontrado: {real}");

        var config = new ConfigurationBuilder().AddJsonFile(real).Build();

        Assert.Equal("true", config["EntraGroup:Enabled"], ignoreCase: true);
        Assert.Equal("8", config["Notificacao:HoraExecucao"]);
        Assert.Equal("45", config["UltimoUso:DiasInatividade"]);
        Assert.Equal("f9ad4fab-8957-479e-8a2a-682e5b445821", config["UltimoUso:SaseAppId"]);
        Assert.Equal("ENV", config["EntraGroup:ClientSecret"]);
    }
}
