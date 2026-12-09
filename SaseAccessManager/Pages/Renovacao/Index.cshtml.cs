using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SaseAccessManager.Notifications;

namespace SaseAccessManager.Pages.Renovacao;

/// <summary>
/// Página anônima de renovação pela chefia. A segurança vem só do token assinado.
/// GET apenas mostra (antivírus de e-mail abre links sozinho); só o POST renova.
/// </summary>
[AllowAnonymous]
public class IndexModel : PageModel
{
    private readonly RenewalService _service;

    public IndexModel(RenewalService service)
    {
        _service = service;
    }

    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

    [BindProperty]
    public int Dias { get; set; } = 30;

    public RenewalView View { get; private set; } = new(RenewalStatus.LinkInvalido);

    public static readonly int[] Presets = [30, 90, 180, 365];

    public async Task OnGetAsync(CancellationToken ct)
    {
        View = await _service.InspectAsync(Token, DateTime.UtcNow, ct);
    }

    public async Task OnPostAsync(CancellationToken ct)
    {
        View = await _service.RenewAsync(Token, Dias, DateTime.UtcNow, ct);
    }
}
