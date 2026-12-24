using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SapProject.Data;
using SapProject.Models;

namespace SapProject.Pages;

public class DeParaModel(AppDbContext db) : PageModel
{
    public List<DeParaClienteMaterial> Mapeamentos { get; set; } = [];

    public async Task OnGetAsync()
    {
        Mapeamentos = await db.DeParaClienteMateriais
            .OrderBy(d => d.CnpjCliente)
            .ThenBy(d => d.CodigoSkuCliente)
            .ToListAsync();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var item = await db.DeParaClienteMateriais.FindAsync(id);
        if (item is not null)
        {
            db.DeParaClienteMateriais.Remove(item);
            await db.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Vínculo {item.CodigoSkuCliente} -> {item.MaterialSap} removido.";
        }

        return RedirectToPage();
    }
}

