using Hangfire;
using Microsoft.EntityFrameworkCore;
using SapProject.Data;
using SapProject.Models;
using SapProject.Services;

namespace SapProject.Jobs;

public class SapIntegrationJobs(
    AppDbContext db,
    SapODataClient sapClient,
    ILogger<SapIntegrationJobs> logger)
{
    [AutomaticRetry(Attempts = 3, DelaysInSeconds = [10, 30, 60])]
    public async Task ProcessarPedidoSapAsync(int pedidoId)
    {
        var pedido = await db.PedidosImportados
            .Include(p => p.Itens)
            .FirstOrDefaultAsync(p => p.Id == pedidoId);

        if (pedido is null)
        {
            logger.LogWarning("Pedido {PedidoId} não encontrado para processamento SAP.", pedidoId);
            return;
        }

        if (pedido.Status == StatusPedido.Sincronizado)
        {
            logger.LogInformation("Pedido {PedidoId} já está sincronizado ({SalesOrder}).", pedidoId, pedido.SalesOrderSap);
            return;
        }

        pedido.Status = StatusPedido.Processando;
        pedido.AtualizadoEm = DateTime.UtcNow;
        pedido.VersionToken = Guid.NewGuid();
        await db.SaveChangesAsync();

        // Pre-POST idempotency check in SAP (prevents duplicate Sales Order after timeout/lost response)
        try
        {
            var existingSapOrder = await sapClient.FindSalesOrderByCustomerPoAsync(
                pedido.NumeroPedidoCliente,
                pedido.SoldToPartySap);

            if (existingSapOrder is not null)
            {
                pedido.Status = StatusPedido.Sincronizado;
                pedido.SalesOrderSap = existingSapOrder.SalesOrder;
                pedido.MensagemErro = null;
                pedido.AtualizadoEm = DateTime.UtcNow;
                pedido.VersionToken = Guid.NewGuid();

                db.LogsIntegracaoSap.Add(new LogIntegracaoSap
                {
                    PedidoImportadoId = pedido.Id,
                    Endpoint = $"/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder?$filter=PurchaseOrderByCustomer eq '{pedido.NumeroPedidoCliente}'",
                    MetodoHttp = "GET",
                    StatusCode = 200,
                    PayloadEnvio = string.Empty,
                    RespostaSap = $"Ordem já existente no SAP: {existingSapOrder.SalesOrder} (idempotência pré-POST).",
                    Sucesso = true,
                    CriadoEm = DateTime.UtcNow
                });

                await db.SaveChangesAsync();
                logger.LogInformation("Pedido {PedidoId} já existia no SAP como ordem {SalesOrder}.", pedido.Id, existingSapOrder.SalesOrder);
                return;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha na consulta pré-POST de idempotência para o pedido {PedidoId}; prosseguindo.", pedido.Id);
        }

        var itemNumber = 10;
        var sapItems = pedido.Itens.Select(i =>
        {
            var payload = new SapSalesOrderItemPayload(
                itemNumber.ToString("D6"),
                i.MaterialSap ?? string.Empty,
                i.Quantidade,
                i.Unidade);
            itemNumber += 10;
            return payload;
        }).ToList();

        SapSalesOrderDeepInsertResult result;
        try
        {
            result = await sapClient.CreateSalesOrderDeepInsertAsync(
                pedido.SoldToPartySap ?? string.Empty,
                pedido.NumeroPedidoCliente,
                pedido.DataEntregaDesejada,
                sapItems);
        }
        catch (Exception ex)
        {
            pedido.Status = StatusPedido.Erro;
            pedido.MensagemErro = ex.Message;
            pedido.AtualizadoEm = DateTime.UtcNow;
            db.LogsIntegracaoSap.Add(new LogIntegracaoSap
            {
                PedidoImportadoId = pedido.Id,
                Endpoint = "/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder",
                MetodoHttp = "POST",
                StatusCode = 0,
                PayloadEnvio = string.Empty,
                RespostaSap = ex.ToString(),
                Sucesso = false,
                CriadoEm = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            throw;
        }

        db.LogsIntegracaoSap.Add(new LogIntegracaoSap
        {
            PedidoImportadoId = pedido.Id,
            Endpoint = "/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder",
            MetodoHttp = "POST",
            StatusCode = result.StatusCode,
            PayloadEnvio = result.PayloadSent,
            RespostaSap = result.RawResponse,
            Sucesso = result.Success,
            CriadoEm = DateTime.UtcNow
        });

        if (result.Success)
        {
            pedido.Status = StatusPedido.Sincronizado;
            pedido.SalesOrderSap = result.SalesOrderNumber;
            pedido.MensagemErro = null;
            pedido.VersionToken = Guid.NewGuid();
            pedido.AtualizadoEm = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return;
        }

        pedido.Status = StatusPedido.Erro;
        pedido.MensagemErro = $"SAP retornou HTTP {result.StatusCode}: {result.RawResponse}";
        pedido.VersionToken = Guid.NewGuid();
        pedido.AtualizadoEm = DateTime.UtcNow;
        await db.SaveChangesAsync();

        // Transient HTTP errors (5xx / 429 / 408) throw so Hangfire AutomaticRetry re-attempts
        if (result.StatusCode >= 500 || result.StatusCode is 429 or 408)
        {
            throw new HttpRequestException(
                $"Erro transitório do SAP Gateway (HTTP {result.StatusCode}): {result.RawResponse}");
        }
    }

    public async Task VerificarEstoqueFefoAsync()
    {
        var stocks = await sapClient.GetMaterialStocksAsync();
        var batches = await sapClient.GetBatchesAsync();
        var products = await sapClient.GetProductsAsync();
        var minConfigs = await db.ConfiguracoesEstoqueMinimo.ToListAsync();

        var totalByMaterial = stocks
            .GroupBy(s => s.Material)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.MatlWrhsStkQtyInMatlBaseUnit));

        var today = DateTime.UtcNow.Date;
        var newAlerts = new List<AlertaFefo>();

        foreach (var stock in stocks)
        {
            var prod = products.FirstOrDefault(p => p.Product == stock.Material);
            var minConfig = minConfigs.FirstOrDefault(c => c.MaterialSap == stock.Material);
            var batch = batches.FirstOrDefault(b => b.Material == stock.Material && b.Batch == stock.Batch);

            var expDate = ODataDateParser.Parse(batch?.ShelfLifeExpirationDate);
            int? daysToExpire = expDate.HasValue ? (int)(expDate.Value.Date - today).TotalDays : null;

            var diasLimite = minConfig?.DiasAlertaValidade ?? 15;
            var isExpiring = daysToExpire.HasValue && daysToExpire.Value <= diasLimite;

            var totalMaterialQty = totalByMaterial.GetValueOrDefault(stock.Material, stock.MatlWrhsStkQtyInMatlBaseUnit);
            var minStock = minConfig?.EstoqueMinimo ?? 0m;
            var isLowStock = minConfig is not null && totalMaterialQty < minStock;

            if (!isExpiring && !isLowStock)
                continue;

            var tipo = (isExpiring, isLowStock) switch
            {
                (true, true) => "CriticoCombinado",
                (true, false) => "VencimentoFEFO",
                (false, true) => "EstoqueMinimo",
                _ => "Outro"
            };

            var severidade = (daysToExpire <= 5 || (isExpiring && isLowStock)) ? "Critico" : "Atencao";

            newAlerts.Add(new AlertaFefo
            {
                MaterialSap = stock.Material,
                DescricaoMaterial = prod?.ProductDescription ?? minConfig?.Descricao ?? stock.Material,
                Lote = stock.Batch,
                TipoAlerta = tipo,
                QuantidadeAtual = stock.MatlWrhsStkQtyInMatlBaseUnit,
                EstoqueMinimo = minStock,
                Unidade = stock.MaterialBaseUnit,
                DataValidade = expDate,
                DiasParaVencer = daysToExpire,
                Severidade = severidade,
                DetectadoEm = DateTime.UtcNow
            });
        }

        // Replace snapshot with latest scan
        var existingAlerts = await db.AlertasFefo.ToListAsync();
        db.AlertasFefo.RemoveRange(existingAlerts);
        db.AlertasFefo.AddRange(newAlerts);
        await db.SaveChangesAsync();

        logger.LogInformation("Verificação FEFO concluída: {Count} alerta(s) ativo(s).", newAlerts.Count);
    }
}

