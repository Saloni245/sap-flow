using Microsoft.EntityFrameworkCore;
using SapProject.Models;

namespace SapProject.Data;

public static class DbSeeder
{
    public static async Task SeedAsync(AppDbContext db)
    {
        if (!await db.ConfiguracoesEstoqueMinimo.AnyAsync())
        {
            db.ConfiguracoesEstoqueMinimo.AddRange(
                new ConfiguracaoEstoqueMinimo { MaterialSap = "MAT-FRANGO-001", Descricao = "Peito de Frango Resfriado Caixa 10kg", EstoqueMinimo = 50, Unidade = "CX", DiasAlertaValidade = 15 },
                new ConfiguracaoEstoqueMinimo { MaterialSap = "MAT-OLEO-002", Descricao = "Óleo de Soja Refinado Balde 20L", EstoqueMinimo = 30, Unidade = "UN", DiasAlertaValidade = 15 },
                new ConfiguracaoEstoqueMinimo { MaterialSap = "MAT-FARINHA-003", Descricao = "Farinha de Trigo Especial Saco 25kg", EstoqueMinimo = 40, Unidade = "SC", DiasAlertaValidade = 15 },
                new ConfiguracaoEstoqueMinimo { MaterialSap = "MAT-QUEIJO-005", Descricao = "Queijo Mussarela Peça 4kg", EstoqueMinimo = 35, Unidade = "PC", DiasAlertaValidade = 15 },
                new ConfiguracaoEstoqueMinimo { MaterialSap = "MAT-MOLHO-006", Descricao = "Molho de Tomate Industrial Bag 5kg", EstoqueMinimo = 25, Unidade = "UN", DiasAlertaValidade = 15 },
                new ConfiguracaoEstoqueMinimo { MaterialSap = "MAT-MANTEIGA-009", Descricao = "Manteiga Sem Sal Bloco 5kg", EstoqueMinimo = 20, Unidade = "CX", DiasAlertaValidade = 15 },
                new ConfiguracaoEstoqueMinimo { MaterialSap = "MAT-SUCO-010", Descricao = "Concentrado de Laranja Tambor 200kg", EstoqueMinimo = 15, Unidade = "UN", DiasAlertaValidade = 15 }
            );
            await db.SaveChangesAsync();
        }
    }
}

