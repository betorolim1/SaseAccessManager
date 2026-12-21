using SaseAccessManager.DTOs;

namespace SaseAccessManager.Services;

/// <summary>Resultado da busca de um usuário no SASE pelo e-mail.</summary>
public enum SaseLookupStatus
{
    /// <summary>Conta ativa encontrada.</summary>
    Active,
    /// <summary>Só existe conta encerrada (terminated): o SASE mantém o e-mail reservado.</summary>
    Terminated,
    /// <summary>Nenhuma conta com esse e-mail.</summary>
    NotFound,
    /// <summary>A consulta à API falhou.</summary>
    Failed
}

public record SaseUserLookup(SaseLookupStatus Status, SaseUserDto? User, string? Error);
