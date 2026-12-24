using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SapProject.Data;
using SapProject.Models;
using SapProject.Services;

namespace SapProject.Pages;

public class IndexModel(
    AppDbContext db,
    OrderProcessingService orderService,
    SapODataClient sapClient,
    IWebHostEnvironment env) : PageModel
{
    public PedidoImportado? PedidoAtual { get; set; }
    public List<SapProduct> SapProducts { get; set; } = [];
    public List<string> SampleFiles { get; set; } = [];
    public string? ErrorMessage { get; set; }
    public string? SuccessMessage { get; set; }
    public int? ExistingPedidoId { get; set; }

    public async Task OnGetAsync(int? pedidoId)
    {
        LoadSamplesList();
        await LoadCatalogSafeAsync();

        if (pedidoId.HasValue)
        {
            PedidoAtual = await db.PedidosImportados
                .Include(p => p.Itens)
                .FirstOrDefaultAsync(p => p.Id == pedidoId.Value);
        }
    }

    public async Task<IActionResult> OnPostUploadAsync(IFormFile? pdfFile)
    {
        LoadSamplesList();
        await LoadCatalogSafeAsync();

        if (pdfFile is null || pdfFile.Length == 0)
        {
            ErrorMessage = "Selecione um arquivo PDF válido.";
            return Page();
        }

        using var ms = new MemoryStream();
        await pdfFile.CopyToAsync(ms);

        return await HandlePdfBytesAsync(pdfFile.FileName, ms.ToArray());
    }

    public async Task<IActionResult> OnPostUseSampleAsync(string sampleName)
    {
        LoadSamplesList();
        await LoadCatalogSafeAsync();

        var samplesDir = ResolveSamplesDir();
        if (samplesDir is null)
        {
            ErrorMessage = "Pasta /samples não encontrada.";
            return Page();
        }

        var safeName = Path.GetFileName(sampleName);
        var fullPath = Path.Combine(samplesDir, safeName);
        if (!System.IO.File.Exists(fullPath))
        {
            ErrorMessage = $"Arquivo de exemplo '{safeName}' não encontrado.";
            return Page();
        }

        var bytes = await System.IO.File.ReadAllBytesAsync(fullPath);
        return await HandlePdfBytesAsync(safeName, bytes);
    }

    public async Task<IActionResult> OnPostApproveAsync(
        int pedidoId,
        string? soldToPartySap,
        Dictionary<int, string> materialMap)
    {
        var (success, error) = await orderService.ApproveAndEnqueueAsync(pedidoId, soldToPartySap, materialMap);
        if (!success)
        {
            LoadSamplesList();
            await LoadCatalogSafeAsync();
            PedidoAtual = await db.PedidosImportados.Include(p => p.Itens).FirstOrDefaultAsync(p => p.Id == pedidoId);
            ErrorMessage = error;
            return Page();
        }

        TempData["SuccessMessage"] = $"Pedido #{pedidoId} aprovado e enfileirado no Hangfire para envio ao SAP (Deep Insert).";
        return RedirectToPage("/Fila");
    }

    private async Task<IActionResult> HandlePdfBytesAsync(string fileName, byte[] bytes)
    {
        try
        {
            var result = await orderService.ProcessPdfUploadAsync(fileName, bytes);
            if (!result.Success)
            {
                ErrorMessage = result.ErrorMessage;
                ExistingPedidoId = result.ExistingPedidoId;
                return Page();
            }

            PedidoAtual = result.Pedido;
            SuccessMessage = "PDF extraído com sucesso! Revise os vínculos De-Para abaixo antes de aprovar.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Falha ao processar PDF: {ex.Message}";
        }

        return Page();
    }

    private async Task LoadCatalogSafeAsync()
    {
        try
        {
            SapProducts = await sapClient.GetProductsAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage ??= $"Aviso: não foi possível conectar ao SAP Gateway ({ex.Message}). Verifique se o sap-mock está rodando.";
        }
    }

    private void LoadSamplesList()
    {
        var dir = ResolveSamplesDir();
        if (dir is null) return;
        SampleFiles = Directory.GetFiles(dir, "*.pdf")
            .Select(Path.GetFileName)
            .Where(n => n is not null)
            .Cast<string>()
            .OrderBy(n => n)
            .ToList();
    }

    private string? ResolveSamplesDir()
    {
        var candidate1 = Path.Combine(env.ContentRootPath, "samples");
        if (Directory.Exists(candidate1)) return candidate1;
        var candidate2 = Path.GetFullPath(Path.Combine(env.ContentRootPath, "..", "samples"));
        return Directory.Exists(candidate2) ? candidate2 : null;
    }
}
