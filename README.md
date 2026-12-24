# SAP-Flow — Integrador Inteligente SAP S/4HANA OData V2 + IA

> Automação ponta a ponta de pedidos B2B em PDF para **SAP ECC / S/4HANA** com **De-Para inteligente de SKUs**, **idempotência SHA-256**, **Deep Insert OData V2 (`X-CSRF-Token`)**, **fila resiliente (Hangfire)** e **alertas de validade FEFO** — tudo containerizado em **Docker**.

---

## O Problema de Negócio

Em muitas indústrias e distribuidoras (especialmente no setor alimentício), pedidos B2B chegam por e-mail em **PDF** com os códigos internos do cliente. Sem ferramentas pagas como o **SAP BTP Document AI (DOX)**, a equipe precisa digitar pedidos manualmente no ERP, gerando retrabalho, risco de duplicidade e perda de visibilidade sobre lotes próximos do vencimento.

O **SAP-Flow** resolve essas **3 dores reais**:

1. **PDF → IA → De-Para Automático:** Extrai CNPJ, cliente, data de entrega e itens com `PdfPig` + **Google Gemini (`gemini-3.5-flash-lite`)**, consulta o parceiro (`API_BUSINESS_PARTNER`) e sugere o Material SAP a partir do catálogo oficial (`API_PRODUCT_SRV`). Ao aprovar, o vínculo `CNPJ + SKU Cliente ↔ Material SAP` é salvo automaticamente para os próximos pedidos.
2. **Integração OData V2 Fiel ao SAP Gateway:** `SapCsrfDelegatingHandler` executa o handshake real de **`X-CSRF-Token: Fetch` + cookies de sessão** (com retry automático em `403`), trata datas legadas `/Date(timestamp)/` e paginação `__next`, e envia a ordem via **Deep Insert** (`A_SalesOrder` + `to_Item`) com **idempotência SHA-256** e reprocessamento via **Hangfire**.
3. **Monitoramento FEFO & Estoque Mínimo:** Job recorrente no Hangfire (a cada 15 min + execução sob demanda) cruza saldo (`API_MATERIAL_STOCK_SRV`) com data de validade do lote (`API_BATCH_SRV` → `ShelfLifeExpirationDate`) e parâmetros de estoque mínimo para alertar risco de vencimento (≤ 15 dias).

---

## Arquitetura da Solução

```mermaid
flowchart LR
    U[Usuário / PDF] --> WEB["SAP-Flow Web<br/>.NET 11 Razor Pages"]
    WEB --> PDF["PdfPig + SHA-256"]
    PDF --> AI["Google Gemini<br/>gemini-3.5-flash-lite"]
    WEB <--> DB[("SQL Server 2022<br/>EF Core + Hangfire")]
    WEB --> HF["Hangfire Worker<br/>Fila + Job FEFO"]
    HF --> CSRF["SapCsrfDelegatingHandler<br/>Basic Auth + X-CSRF-Token"]
    CSRF <--> MOCK["Mock SAP Gateway<br/>.NET 11 OData V2"]
```

> **Transparência Arquitetural:** O Sandbox público do *SAP Business Accelerator Hub* (`api.sap.com`) é somente leitura (`GET`). Para viabilizar o fluxo completo de escrita (`POST` com Deep Insert e validação real de `X-CSRF-Token` + cookies retornando `403` quando ausente), o projeto inclui o **`sap-mock`** em C# (.NET 11) seguindo os contratos OData V2 oficiais (`/sap/opu/odata/sap/...`) com persistência em JSON.

---

## Stack Tecnológica

| Camada | Tecnologia | Responsabilidade |
| :--- | :--- | :--- |
| **Aplicação Web & Worker** | **C# (.NET 11) + Razor Pages + Bootstrap 5** | Interface operacional, upload/revisão, fila de integração e painel FEFO |
| **Processamento Assíncrono** | **Hangfire + Hangfire.SqlServer** | Fila persistente, retries automáticos (`[AutomaticRetry]`), reprocessamento manual e job recorrente FEFO |
| **Extração & IA** | **PdfPig + Google Gemini API** | Leitura de PDFs, hash SHA-256 e sugestão inteligente de materiais SAP |
| **Banco de Dados** | **SQL Server 2022 + EF Core 11** | Pedidos, `DeParaClienteMaterial`, `LogIntegracaoSap`, `AlertaFefo`, `ConfiguracaoEstoqueMinimo` e storage do Hangfire |
| **Mock SAP Gateway** | **C# (.NET 11) Web API** | Simulação OData V2 com Basic Auth, `X-CSRF-Token`, `/Date(ms)/` e paginação `__next` |
| **Qualidade & Testes** | **xUnit + WebApplicationFactory + EF InMemory** | Testes automatizados de contrato OData V2, CSRF/403, Deep Insert, PdfPig, De-Para e FEFO |
| **Infraestrutura** | **Docker & Docker Compose** | Orquestração dos 3 containers (`sqlserver`, `sap-mock`, `sap-flow-web`) |

---

## Serviços SAP OData V2 Simulados (`sap-mock`)

- `API_BUSINESS_PARTNER/A_BusinessPartner` — Resolução automática de `SoldToParty` via `TaxNumber1` (CNPJ)
- `API_PRODUCT_SRV/A_Product` — Catálogo de materiais para sugestão via IA e revisão De-Para
- `API_MATERIAL_STOCK_SRV/A_MaterialStock` — Saldo atual por material e lote
- `API_BATCH_SRV/Batch` — Data de fabricação e validade (`ShelfLifeExpirationDate` em `/Date(ms)/`)
- `API_SALES_ORDER_SRV/A_SalesOrder` — Criação de ordem via **Deep Insert** com `to_Item`

---

## Telas do Sistema

1. **Upload & Revisão (`/`):** Envio de PDF (ou seleção rápida dos 3 PDFs da pasta `/samples`), visualização do JSON extraído, revisão dos vínculos De-Para e aprovação em 1 clique.
2. **Fila & Logs (`/Fila`):** Acompanhamento de status (`Rascunho`, `Aguardando`, `Processando`, `Sincronizado`, `Erro`), inspeção do payload enviado/resposta SAP e botão **Reprocessar**.
3. **Alertas FEFO (`/AlertasFefo`):** Painel de lotes críticos próximos do vencimento e itens abaixo do estoque mínimo, com botão **Verificar Agora**.
4. **De-Para SKUs (`/DePara`):** Gestão dos vínculos aprendidos (`CNPJ + SKU Cliente ↔ Material SAP`).
5. **Hangfire Dashboard (`/hangfire`):** Monitoramento em tempo real dos jobs e retries.

---

## Como Executar

### Pré-requisitos
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (ou .NET 11 SDK para rodar localmente)
- *(Opcional)* Uma chave de API do [Google AI Studio](https://aistudio.google.com/) (`GEMINI_API_KEY`). **Sem chave configurada, o sistema ativa automaticamente um parser local de fallback**, permitindo testar os PDFs de `/samples` imediatamente sem nenhum cadastro externo.

### Subir tudo com Docker Compose
1. Configure sua chave do Gemini em `SapProject/appsettings.Development.json` ou via variável de ambiente `GEMINI_API_KEY`.
2. Na raiz do projeto, execute:
   ```powershell
   docker compose up --build
   ```
3. Acesse no navegador:
   - **SAP-Flow (Razor Pages):** `http://localhost:5080`
   - **Hangfire Dashboard:** `http://localhost:5080/hangfire`
   - **Mock SAP Gateway:** `http://localhost:5100`

### Testar o fluxo em 1 minuto (PDFs em `/samples`)
Na tela inicial (`/`), clique nos botões de exemplo:
- `pedido_01_vale_verde_novos_skus.pdf` → testa extração via Gemini + sugestão de Material SAP + gravação automática do De-Para.
- `pedido_02_vale_verde_recorrente.pdf` → mesmo cliente: os SKUs já vêm preenchidos automaticamente pelo De-Para salvo.
- `pedido_03_paulista_alimentos.pdf` → outro parceiro (`API_BUSINESS_PARTNER`) e novos materiais.

### Rodar Testes Automatizados (`SapProject.Tests`)
```powershell
dotnet test
```
Cobre autenticação Basic + `403` sem `X-CSRF-Token`, Deep Insert `A_SalesOrder`, paginação `__next`, filtro `$filter`, parser `/Date(ms)/`, extração `PdfPig` + SHA-256, aprovação com gravação de De-Para e cálculo de alertas FEFO.
