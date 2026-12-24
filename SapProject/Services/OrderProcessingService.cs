using Hangfire;
using Microsoft.EntityFrameworkCore;
using SapProject.Data;
using SapProject.Jobs;
using SapProject.Models;

namespace SapProject.Services;

public record UploadOrderResult(bool Success, string? ErrorMessage, PedidoImportado? Pedido, int? ExistingPedidoId = null);

public class OrderProcessingService(
    AppDbContext db,
    PdfExtractorService pdfExtractor,
    GeminiOrderParserService geminiParser,
    SapODataClient sapClient,
    IBackgroundJobClient backgroundJobs)
{
    public async Task<UploadOrderResult> ProcessPdfUploadAsync(string fileName, byte[] pdfBytes, CancellationToken ct = default)
    {
        var (pdfText, sha256) = pdfExtractor.ExtractTextAndHash(pdfBytes);

        if (string.IsNullOrWhiteSpace(pdfText))
            return new UploadOrderResult(false, "Não foi possível extrair texto do PDF enviado.", null);

        // Idempotency rule: block if already Aguardando/Processando/Sincronizado; allow if previous was Erro or Rascunho
        var existing = await db.PedidosImportados
            .Where(p => p.HashSha256 == sha256 &&
                        (p.Status == StatusPedido.Aguardando ||
                         p.Status == StatusPedido.Processando ||
                         p.Status == StatusPedido.Sincronizado))
            .OrderByDescending(p => p.Id)
            .FirstOrDefaultAsync(ct);

        if (existing is not null)
        {
            return new UploadOrderResult(
                false,
                $"Este PDF já foi importado (Pedido #{existing.Id} - Status: {existing.Status}). Idempotência SHA-256 bloqueou o reenvio duplicado.",
                null,
                existing.Id);
        }

        var sapProducts = await sapClient.GetProductsAsync(ct);
        var (extracted, rawJson) = await geminiParser.ExtractOrderAsync(pdfText, sapProducts, ct);

        var cnpjClean = new string((extracted.Cnpj ?? string.Empty).Where(char.IsDigit).ToArray());

        // Business-key idempotency: block same CNPJ + NumeroPedido even across different PDF files
        if (!string.IsNullOrWhiteSpace(cnpjClean) && !string.IsNullOrWhiteSpace(extracted.NumeroPedido))
        {
            var duplicateOrder = await db.PedidosImportados
                .Where(p => p.CnpjCliente == cnpjClean &&
                            p.NumeroPedidoCliente == extracted.NumeroPedido &&
                            (p.Status == StatusPedido.Aguardando ||
                             p.Status == StatusPedido.Processando ||
                             p.Status == StatusPedido.Sincronizado))
                .OrderByDescending(p => p.Id)
                .FirstOrDefaultAsync(ct);

            if (duplicateOrder is not null)
            {
                return new UploadOrderResult(
                    false,
                    $"Pedido '{extracted.NumeroPedido}' para o CNPJ {cnpjClean} já foi importado (Pedido #{duplicateOrder.Id} - Status: {duplicateOrder.Status}).",
                    null,
                    duplicateOrder.Id);
            }
        }

        var bp = await sapClient.GetBusinessPartnerByCnpjAsync(cnpjClean, ct);

        var deParaList = await db.DeParaClienteMateriais
            .Where(d => d.CnpjCliente == cnpjClean)
            .ToListAsync(ct);

        DateTime? dataEntrega = null;
        if (DateTime.TryParse(extracted.DataEntrega, out var dt))
            dataEntrega = DateTime.SpecifyKind(dt, DateTimeKind.Utc);

        var pedido = new PedidoImportado
        {
            NomeArquivo = fileName,
            HashSha256 = sha256,
            NumeroPedidoCliente = extracted.NumeroPedido,
            CnpjCliente = cnpjClean,
            NomeCliente = bp?.BusinessPartnerFullName ?? extracted.NomeCliente,
            SoldToPartySap = bp?.BusinessPartner,
            Status = StatusPedido.Rascunho,
            JsonExtraido = rawJson,
            DataEntregaDesejada = dataEntrega,
            CriadoEm = DateTime.UtcNow,
            AtualizadoEm = DateTime.UtcNow
        };

        foreach (var item in extracted.Itens)
        {
            var mapped = deParaList.FirstOrDefault(d =>
                string.Equals(d.CodigoSkuCliente, item.CodigoSkuCliente, StringComparison.OrdinalIgnoreCase));

            var suggestedProduct = mapped is null && !string.IsNullOrWhiteSpace(item.MaterialSapSugerido)
                ? sapProducts.FirstOrDefault(p => p.Product == item.MaterialSapSugerido)
                : null;

            pedido.Itens.Add(new PedidoImportadoItem
            {
                CodigoSkuCliente = item.CodigoSkuCliente,
                DescricaoCliente = item.DescricaoCliente,
                MaterialSap = mapped?.MaterialSap ?? suggestedProduct?.Product,
                DescricaoMaterialSap = mapped?.DescricaoMaterialSap ?? suggestedProduct?.ProductDescription,
                Quantidade = item.Quantidade,
                Unidade = mapped?.UnidadeSap ?? suggestedProduct?.BaseUnit ?? item.Unidade,
                SugeridoPorIa = mapped is null && suggestedProduct is not null,
                ConfiancaIa = mapped is null ? item.ConfiancaSugestao : 1.0m
            });
        }

        db.PedidosImportados.Add(pedido);
        await db.SaveChangesAsync(ct);

        return new UploadOrderResult(true, null, pedido);
    }

    public async Task<(bool Success, string? Error)> ApproveAndEnqueueAsync(
        int pedidoId,
        string? soldToPartySap,
        Dictionary<int, string> itemMaterialOverrides,
        CancellationToken ct = default)
    {
        var pedido = await db.PedidosImportados
            .Include(p => p.Itens)
            .FirstOrDefaultAsync(p => p.Id == pedidoId, ct);

        if (pedido is null)
            return (false, "Pedido não encontrado.");

        if (pedido.Status is not (StatusPedido.Rascunho or StatusPedido.Erro))
            return (false, "Pedido já enviado ou em processamento.");

        if (!string.IsNullOrWhiteSpace(soldToPartySap))
            pedido.SoldToPartySap = soldToPartySap.Trim();

        if (string.IsNullOrWhiteSpace(pedido.SoldToPartySap))
            return (false, "SoldToParty (Cliente SAP) não resolvido. Selecione ou informe o código do parceiro SAP.");

        var sapProducts = await sapClient.GetProductsAsync(ct);

        foreach (var item in pedido.Itens)
        {
            if (itemMaterialOverrides.TryGetValue(item.Id, out var matCode) && !string.IsNullOrWhiteSpace(matCode))
            {
                item.MaterialSap = matCode.Trim();
            }

            if (string.IsNullOrWhiteSpace(item.MaterialSap))
                return (false, $"Item '{item.CodigoSkuCliente}' ainda não possui Material SAP vinculado.");

            var sapProd = sapProducts.FirstOrDefault(p => p.Product == item.MaterialSap);
            if (sapProd is not null)
            {
                item.DescricaoMaterialSap = sapProd.ProductDescription;
                item.Unidade = sapProd.BaseUnit;
            }

            // Upsert De-Para automatically for future PDFs
            var existingMap = await db.DeParaClienteMateriais
                .FirstOrDefaultAsync(d => d.CnpjCliente == pedido.CnpjCliente &&
                                          d.CodigoSkuCliente == item.CodigoSkuCliente, ct);

            if (existingMap is null)
            {
                db.DeParaClienteMateriais.Add(new DeParaClienteMaterial
                {
                    CnpjCliente = pedido.CnpjCliente,
                    CodigoSkuCliente = item.CodigoSkuCliente,
                    MaterialSap = item.MaterialSap,
                    DescricaoMaterialSap = item.DescricaoMaterialSap ?? string.Empty,
                    UnidadeSap = item.Unidade,
                    AtualizadoEm = DateTime.UtcNow
                });
            }
            else if (existingMap.MaterialSap != item.MaterialSap)
            {
                existingMap.MaterialSap = item.MaterialSap;
                existingMap.DescricaoMaterialSap = item.DescricaoMaterialSap ?? string.Empty;
                existingMap.UnidadeSap = item.Unidade;
                existingMap.AtualizadoEm = DateTime.UtcNow;
            }
        }

        pedido.Status = StatusPedido.Aguardando;
        pedido.MensagemErro = null;
        pedido.AtualizadoEm = DateTime.UtcNow;
        pedido.VersionToken = Guid.NewGuid();

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return (false, "Pedido já enviado ou em processamento.");
        }

        backgroundJobs.Enqueue<SapIntegrationJobs>(job => job.ProcessarPedidoSapAsync(pedido.Id));
        return (true, null);
    }
}

