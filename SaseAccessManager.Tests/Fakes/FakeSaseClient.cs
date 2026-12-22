using SaseAccessManager.DTOs;
using SaseAccessManager.Services;

namespace SaseAccessManager.Tests.Fakes;

/// <summary>SASE em memória: tudo dá certo, exceto o que o teste configurar.</summary>
public class FakeSaseClient : ISaseClient
{
    public Func<SaseCreateUserRequest, (bool, bool, string?, string?)> AoCriar { get; set; } = _ => (true, false, "sase-1", null);
    public Func<string, (bool, string?)> AoRemover { get; set; } = _ => (true, null);
    public Func<string, (bool, string?)> AoIncluirNoGrupo { get; set; } = _ => (true, null);
    public SaseUserLookup Lookup { get; set; } = new(SaseLookupStatus.NotFound, null, null);

    public Task<(bool Success, bool AlreadyExists, string? UserId, string? Error)> CreateUser(SaseCreateUserRequest request) =>
        Task.FromResult(AoCriar(request));
    public Task<(bool Success, string? Error)> DeleteUser(string saseUserId) => Task.FromResult(AoRemover(saseUserId));
    public Task<IReadOnlyList<GroupItem>> GetGroupsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<GroupItem>>([]);
    public Task<(bool Success, string? Error)> AddUserToGroup(string groupId, string userId) => Task.FromResult(AoIncluirNoGrupo(groupId));
    public Task<(bool Success, string? Error)> RemoveUserFromGroup(string groupId, string userId) => Task.FromResult<(bool, string?)>((true, null));
    public Task<SaseUserDto?> GetUserByEmailAsync(string email, CancellationToken ct = default) => Task.FromResult(Lookup.User);
    public Task<SaseUserLookup> LookupUserByEmailAsync(string email, CancellationToken ct = default) => Task.FromResult(Lookup);
    public Task<List<SaseUserDto>> GetAllUsersAsync(CancellationToken ct = default) => Task.FromResult(new List<SaseUserDto>());
}
