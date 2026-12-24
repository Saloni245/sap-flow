using Hangfire;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SapProject.Data;
using SapProject.Jobs;
using SapProject.Models;

namespace SapProject.Pages;

public class FilaModel(AppDbContext db, IBackgroundJobClient backgroundJobs) : PageModel
{
    public List<PedidoImportado> Pedidos { get; set; } = [];

    public async Task OnGetAsync()
    {
        Pedidos = await db.PedidosImportados
            .Include(p => p.Itens)
            .Include(p => p.Logs)
            .OrderByDescending(p => p.Id)
            .ToListAsync();
    }

    public async Task<IActionResult> OnPostReprocessarAsync(int pedidoId)
    {
        var pedido = await db.PedidosImportados.FindAsync(pedidoId);
        if (pedido is not null && pedido.Status == StatusPedido.Erro)
        {
            pedido.Status = StatusPedido.Aguardando;
            pedido.MensagemErro = null;
            pedido.AtualizadoEm = DateTime.UtcNow;
            await db.SaveChangesAsync();

            backgroundJobs.Enqueue<SapIntegrationJobs>(job => job.ProcessarPedidoSapAsync(pedido.Id));
            TempData["SuccessMessage"] = $"Pedido #{pedidoId} reenfileirado no Hangfire para reprocessamento.";
        }

        return RedirectToPage();
    }
}

