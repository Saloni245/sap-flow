using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SapProject.Data;
using SapProject.Jobs;
using SapProject.Models;

namespace SapProject.Pages;

public class AlertasFefoModel(AppDbContext db, SapIntegrationJobs jobs) : PageModel
{
    public List<AlertaFefo> Alertas { get; set; } = [];
    public List<ConfiguracaoEstoqueMinimo> Configuracoes { get; set; } = [];
    public string? ErrorMessage { get; set; }

    public async Task OnGetAsync()
    {
        Alertas = await db.AlertasFefo
            .OrderBy(a => a.DiasParaVencer ?? int.MaxValue)
            .ToListAsync();

        Configuracoes = await db.ConfiguracoesEstoqueMinimo
            .OrderBy(c => c.MaterialSap)
            .ToListAsync();
    }

    public async Task<IActionResult> OnPostVerificarAgoraAsync()
    {
        try
        {
            await jobs.VerificarEstoqueFefoAsync();
            TempData["SuccessMessage"] = "Varredura FEFO & Estoque Mínimo executada com sucesso contra o SAP Gateway.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Erro ao consultar SAP Gateway: {ex.Message}";
            await OnGetAsync();
            return Page();
        }

        return RedirectToPage();
    }
}

