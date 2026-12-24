using System.ComponentModel.DataAnnotations;

namespace SapProject.Models;

public enum StatusPedido
{
    Rascunho = 0,
    Aguardando = 1,
    Processando = 2,
    Sincronizado = 3,
    Erro = 4
}

public class PedidoImportado
{
    public int Id { get; set; }
    public string NomeArquivo { get; set; } = string.Empty;
    public string HashSha256 { get; set; } = string.Empty;
    public string NumeroPedidoCliente { get; set; } = string.Empty;
    public string CnpjCliente { get; set; } = string.Empty;
    public string NomeCliente { get; set; } = string.Empty;
    public string? SoldToPartySap { get; set; }
    public string? SalesOrderSap { get; set; }
    public StatusPedido Status { get; set; } = StatusPedido.Rascunho;
    public string JsonExtraido { get; set; } = "{}";
    public DateTime? DataEntregaDesejada { get; set; }
    public DateTime CriadoEm { get; set; } = DateTime.UtcNow;
    public DateTime AtualizadoEm { get; set; } = DateTime.UtcNow;
    public string? MensagemErro { get; set; }

    [ConcurrencyCheck]
    public Guid VersionToken { get; set; } = Guid.NewGuid();

    public List<PedidoImportadoItem> Itens { get; set; } = [];
    public List<LogIntegracaoSap> Logs { get; set; } = [];
}

public class PedidoImportadoItem
{
    public int Id { get; set; }
    public int PedidoImportadoId { get; set; }
    public PedidoImportado? PedidoImportado { get; set; }

    public string CodigoSkuCliente { get; set; } = string.Empty;
    public string DescricaoCliente { get; set; } = string.Empty;
    public string? MaterialSap { get; set; }
    public string? DescricaoMaterialSap { get; set; }
    public decimal Quantidade { get; set; }
    public string Unidade { get; set; } = "UN";
    public bool SugeridoPorIa { get; set; }
    public decimal? ConfiancaIa { get; set; }
}

public class DeParaClienteMaterial
{
    public int Id { get; set; }
    public string CnpjCliente { get; set; } = string.Empty;
    public string CodigoSkuCliente { get; set; } = string.Empty;
    public string MaterialSap { get; set; } = string.Empty;
    public string DescricaoMaterialSap { get; set; } = string.Empty;
    public string UnidadeSap { get; set; } = "UN";
    public DateTime AtualizadoEm { get; set; } = DateTime.UtcNow;
}

public class LogIntegracaoSap
{
    public int Id { get; set; }
    public int PedidoImportadoId { get; set; }
    public PedidoImportado? PedidoImportado { get; set; }

    public string Endpoint { get; set; } = string.Empty;
    public string MetodoHttp { get; set; } = string.Empty;
    public int StatusCode { get; set; }
    public string PayloadEnvio { get; set; } = string.Empty;
    public string RespostaSap { get; set; } = string.Empty;
    public bool Sucesso { get; set; }
    public DateTime CriadoEm { get; set; } = DateTime.UtcNow;
}

public class ConfiguracaoEstoqueMinimo
{
    public int Id { get; set; }
    public string MaterialSap { get; set; } = string.Empty;
    public string Descricao { get; set; } = string.Empty;
    public decimal EstoqueMinimo { get; set; }
    public string Unidade { get; set; } = "UN";
    public int DiasAlertaValidade { get; set; } = 15;
}

public class AlertaFefo
{
    public int Id { get; set; }
    public string MaterialSap { get; set; } = string.Empty;
    public string DescricaoMaterial { get; set; } = string.Empty;
    public string Lote { get; set; } = string.Empty;
    public string TipoAlerta { get; set; } = string.Empty;
    public decimal QuantidadeAtual { get; set; }
    public decimal EstoqueMinimo { get; set; }
    public string Unidade { get; set; } = "UN";
    public DateTime? DataValidade { get; set; }
    public int? DiasParaVencer { get; set; }
    public string Severidade { get; set; } = "Atencao";
    public DateTime DetectadoEm { get; set; } = DateTime.UtcNow;
}

