using Microsoft.EntityFrameworkCore;
using SapProject.Models;

namespace SapProject.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<PedidoImportado> PedidosImportados => Set<PedidoImportado>();
    public DbSet<PedidoImportadoItem> PedidosImportadosItens => Set<PedidoImportadoItem>();
    public DbSet<DeParaClienteMaterial> DeParaClienteMateriais => Set<DeParaClienteMaterial>();
    public DbSet<LogIntegracaoSap> LogsIntegracaoSap => Set<LogIntegracaoSap>();
    public DbSet<ConfiguracaoEstoqueMinimo> ConfiguracoesEstoqueMinimo => Set<ConfiguracaoEstoqueMinimo>();
    public DbSet<AlertaFefo> AlertasFefo => Set<AlertaFefo>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<PedidoImportado>(entity =>
        {
            entity.HasIndex(e => e.HashSha256);
            entity.Property(e => e.NomeArquivo).HasMaxLength(255);
            entity.Property(e => e.HashSha256).HasMaxLength(64);
            entity.Property(e => e.CnpjCliente).HasMaxLength(20);
            entity.Property(e => e.NumeroPedidoCliente).HasMaxLength(60);
            entity.Property(e => e.SoldToPartySap).HasMaxLength(20);
            entity.Property(e => e.SalesOrderSap).HasMaxLength(20);
        });

        modelBuilder.Entity<DeParaClienteMaterial>(entity =>
        {
            entity.HasIndex(e => new { e.CnpjCliente, e.CodigoSkuCliente }).IsUnique();
            entity.Property(e => e.CnpjCliente).HasMaxLength(20);
            entity.Property(e => e.CodigoSkuCliente).HasMaxLength(80);
            entity.Property(e => e.MaterialSap).HasMaxLength(40);
        });

        modelBuilder.Entity<PedidoImportadoItem>(entity =>
        {
            entity.Property(e => e.Quantidade).HasPrecision(18, 2);
            entity.Property(e => e.ConfiancaIa).HasPrecision(5, 4);
        });

        modelBuilder.Entity<ConfiguracaoEstoqueMinimo>(entity =>
        {
            entity.HasIndex(e => e.MaterialSap).IsUnique();
            entity.Property(e => e.MaterialSap).HasMaxLength(40);
            entity.Property(e => e.EstoqueMinimo).HasPrecision(18, 2);
        });

        modelBuilder.Entity<AlertaFefo>(entity =>
        {
            entity.Property(e => e.QuantidadeAtual).HasPrecision(18, 2);
            entity.Property(e => e.EstoqueMinimo).HasPrecision(18, 2);
        });
    }
}

