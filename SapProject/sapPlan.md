# Especificação Técnica & Plano Ágil: `SAP-Flow` (Integrador SAP OData V2 + IA)

> **Nota para Agentes de IA (Coding Agents):** Este documento é a especificação oficial do projeto **`SAP-Flow`**. Leia a **Seção 0** e a **Seção 2** antes de gerar código. Priorize simplicidade, código limpo e entrega funcional rápida (MVP de 4 dias) usando **100% C# (.NET 8)** em uma única Solution (`SapFlow.sln`) com dois projetos: **ASP.NET Core Razor Pages** (`SapFlow.Web`) e **Minimal API** (`SapFlow.SapMock`).

**Objetivo:** Construir em **4 dias** um projeto prático, visual e tecnicamente fiel ao SAP real para chamar atenção de indústrias, alimentícias e consultorias, unindo **C# (.NET 8)**, **Razor Pages**, **Hangfire**, **IA**, **SQL** e **SAP OData V2** — sem precisar pagar licença corporativa de SAP.

---

## 0. Instruções Diretas para a IA Agêntica

### Decisões de Arquitetura (Não alterar sem pedir)
1. **Solution Única (`SapFlow.sln` em .NET 8):** Facilita rodar e debugar ambos os projetos juntos no Visual Studio (`Multiple Startup Projects`) e no Docker.
2. **Aplicação Principal (`SapFlow.Web`):** Template **`ASP.NET Core Web App (Razor Pages)`** (`.NET 8.0 LTS`, `Authentication: None`), servindo:
   - UI em **Razor Pages** (Bootstrap 5 + tema Bootswatch `Zephyr` ou `Flatly` + Bootstrap Icons via CDN).
   - Endpoints REST auxiliares (`app.MapControllers();`) se necessário + **Hangfire Dashboard** em `/hangfire`.
   - Toda a regra de negócio encapsulada em **Services** (`SapClientService`, `PdfAiService`, `DeParaService`, `FefoMonitorService`).
3. **Mock SAP Gateway (`SapFlow.SapMock`):** Projeto isolado **`ASP.NET Core Web API` (Minimal API .NET 8)** rodando em porta separada (ex.: `http://localhost:5005` / `http://sap-mock:8080` no Docker) simulando **OData V2** (`/sap/opu/odata/sap/...`). **Obrigatório** porque o Sandbox público do `api.sap.com` é somente leitura (`GET`).
4. **Banco de Dados:** **PostgreSQL 16** (via EF Core 8 `Npgsql.EntityFrameworkCore.PostgreSQL` + `Hangfire.PostgreSql`).
5. **Extração de PDF + IA:** Ler texto do PDF no `.NET 8` com **`UglyToad.PdfPig`** e enviar para LLM (OpenAI/Anthropic/Gemini via `HttpClient`) pedindo **JSON estrito**. Incluir um modo **Fallback/Demo** caso a variável de API Key não esteja configurada (ex.: parser determinístico para os PDFs de exemplo em `/samples`).

### Estrutura de Pastas Esperada
```text
sap-flow/
├── SapFlow.sln
├── docker-compose.yml
├── .env.example
├── README.md
├── samples/                          # 2-3 PDFs reais de exemplo (pedidos de compra fictícios)
├── SapFlow.SapMock/                  # Minimal API (.NET 8) simulando SAP Gateway OData V2
│   ├── Dockerfile
│   ├── Program.cs
│   └── Data/                         # Dados mock em memória (produtos, parceiros, estoque, lotes)
└── SapFlow.Web/                      # ASP.NET Core 8 Razor Pages + Hangfire + EF Core
    ├── Dockerfile
    ├── Program.cs
    ├── Data/                         # AppDbContext + Migrations
    ├── Models/                       # Entidades e DTOs OData V2
    ├── Services/                     # SapCsrfDelegatingHandler, SapClientService, PdfAiService...
    ├── Jobs/                         # Hangfire jobs (EnvioPedidoJob, MonitorFefoJob)
    └── Pages/
        ├── Index.cshtml              # Upload PDF + Prévia IA + Tabela De-Para + Botão "Aprovar e Enviar"
        ├── Fila.cshtml               # Monitor de pedidos (Aguardando/Sincronizado/Erro) + Botão "Reprocessar"
        └── Alertas.cshtml            # Monitor FEFO (lotes próximos do vencimento / estoque mínimo)
```

### Contratos SAP OData V2 (Regras Rígidas)
- **Prefixo de rotas no Mock:** `/sap/opu/odata/sap/<SERVICO>/<Entidade>`
- **Formato de datas OData V2:** `"/Date(1798761600000)/"` (implementar `JsonConverter` ou parser dedicado em C#).
- **Paginação OData V2:** suporte a `{ "d": { "results": [...], "__next": "..." } }` nas respostas `GET`.
- **CSRF Token (Obrigatório em `POST`):**
  1. `SapCsrfDelegatingHandler` faz `GET` no serviço com header `X-CSRF-Token: Fetch`.
  2. Mock retorna header `X-CSRF-Token: <token>` + cookie `SAP_SESSIONID_MOCK=...`.
  3. `POST` subsequente envia `X-CSRF-Token` + cookie; se faltar ou for inválido, o Mock **DEVE retornar `HTTP 403`**.
- **Deep Insert na `API_SALES_ORDER_SRV` (`POST /sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder`):**
  Enviar cabeçalho + `to_Item` aninhado no mesmo `POST`:
  ```json
  {
    "SalesOrderType": "OR",
    "SalesOrganization": "1000",
    "DistributionChannel": "10",
    "OrganizationDivision": "00",
    "SoldToParty": "0001000001",
    "PurchaseOrderByCustomer": "PED-2026-001",
    "to_Item": {
      "results": [
        { "SalesOrderItem": "10", "Material": "MAT-FRANGO-01", "RequestedQuantity": "100", "RequestedQuantityUnit": "KG" }
      ]
    }
  }
  ```

### Schema Mínimo do Banco (PostgreSQL / EF Core)
1. `PedidoImportado`: `Id`, `ArquivoNome`, `HashSha256` *(único — garante idempotência)*, `CnpjCliente`, `NumeroPedidoCliente`, `JsonExtraido`, `Status` (`PendenteRevisao`, `NaFila`, `Sincronizado`, `Erro`), `SapSalesOrderId`, `CriadoEm`, `AtualizadoEm`.
2. `DeParaClienteMaterial`: `Id`, `CnpjCliente`, `CodigoSkuCliente`, `DescricaoCliente`, `MaterialSap`, `CriadoEm` *(índice único em `CnpjCliente + CodigoSkuCliente`)*.
3. `LogIntegracaoSap`: `Id`, `PedidoImportadoId`, `Endpoint`, `HttpStatus`, `PayloadEnviado`, `RespostaSap`, `DataHora`.
4. `AlertaFefo`: `Id`, `MaterialSap`, `DescricaoMaterial`, `Lote`, `QuantidadeDisponivel`, `DataValidade`, `DiasParaVencer`, `NivelAlerta` (`Critico`, `Atencao`), `VerificadoEm`.

### Variáveis de Ambiente (`.env.example`)
- `ConnectionStrings__DefaultConnection`
- `SapGateway__BaseUrl` (`http://localhost:5005` local no VS, ou `http://sap-mock:8080` no Docker)
- `SapGateway__UseSandbox` (`false` por padrão; `true` apenas para `GET` no `api.sap.com`)
- `AiExtractor__ApiKey` (opcional — se vazio, usar fallback local para os PDFs de exemplo)

---

## 1. Conceito do Projeto (`SAP-Flow` — Order & Stock AI Integrator)

Um MVP enxuto que resolve **3 dores reais** de indústrias e empresas alimentícias com SAP:
1. **Fim da digitação manual de pedidos (PDF → De-Para → SAP):** O usuário sobe um PDF de pedido de compra; uma IA extrai CNPJ, itens e quantidades, cruza com a tabela **De-Para (`Cliente ↔ Material SAP`)** e permite aprovação em 1 clique (salvando novos vínculos De-Para automaticamente).
2. **Fila resiliente com OData V2 real:** O back-end em **.NET 8 + Hangfire** garante idempotência (hash único para não duplicar pedido), executa o fluxo real **`X-CSRF-Token: Fetch` + cookies** e cria a ordem via **Deep Insert** na `API_SALES_ORDER_SRV`.
3. **Alerta de estoque crítico e validade (FEFO):** Job no Hangfire cruza saldo/lote (`API_MATERIAL_STOCK_SRV`) com a data de vencimento do lote (`API_BATCH_SRV` → `ShelfLifeExpirationDate`) para alertar risco de vencimento — diferencial forte para alimentícias.

### Como rodar sem licença paga de SAP?
- O Sandbox público do **SAP Business Accelerator Hub (`api.sap.com`)** é **somente leitura (`GET`)** com dados demo — útil apenas para validar schemas e consultas.
- Para o fluxo completo de criação (`POST` com Deep Insert e `X-CSRF-Token`), o projeto inclui o **Mock Server SAP OData V2** em Docker simulando `/sap/opu/odata/sap/...`, formato de datas `/Date(timestamp)/` e paginação `__next`, rodando tudo localmente com **`docker compose up`**.

---

## 2. Arquitetura Ágil e Enxuta (3 Containers no Docker)

| Camada | Tecnologia | Papel no Projeto |
| :--- | :--- | :--- |
| **App Principal (`SapFlow.Web`)** | **C# (.NET 8) + Razor Pages + Hangfire + PdfPig** | UI corporativa (3 páginas), extração PDF + IA, tabela De-Para, idempotência, `X-CSRF-Token`, **Deep Insert** OData V2 e `/hangfire` |
| **Mock SAP Gateway (`SapFlow.SapMock`)** | **C# (.NET 8 Minimal API)** | Projeto isolado simulando OData V2 (`/sap/opu/odata/sap/...`), validando `X-CSRF-Token: Fetch` + cookies e expondo os 5 serviços SAP |
| **Banco de Dados** | **PostgreSQL 16** | Pedidos, `DeParaClienteMaterial`, logs de conciliação, alertas FEFO e storage do Hangfire |

---

## 3. Plano de Execução Ágil (4 Dias + Critérios de Aceite)

### Dia 1 — Mock SAP OData V2 + Banco + Estrutura (4–5h)
- [ ] Criar Solution `SapFlow.sln` com `/SapFlow.Web`, `/SapFlow.SapMock`, `/samples` e `docker-compose.yml`.
- [ ] Implementar **`SapFlow.SapMock` em C# (.NET 8 Minimal API)** com dados realistas (ex.: insumos alimentícios e lotes próximos do vencimento) nos endpoints:
  - `API_BUSINESS_PARTNER` (`A_BusinessPartner`)
  - `API_PRODUCT_SRV` (`A_Product`)
  - `API_MATERIAL_STOCK_SRV` (`A_MaterialStock`)
  - `API_BATCH_SRV` (`Batch` com `ShelfLifeExpirationDate`)
  - `API_SALES_ORDER_SRV` (`A_SalesOrder` aceitando **Deep Insert** com `to_Item`)
- [ ] Implementar no Mock validação de **`X-CSRF-Token: Fetch` + cookie de sessão** em qualquer `POST` (retornando `403` se faltar).
- **Critério de Aceite (DoD Dia 1):** `curl` (ou Swagger do `SapFlow.SapMock`) consegue buscar produtos/lotes (`GET`), obter CSRF token e criar uma Sales Order (`POST`) recebendo `201 Created`; `POST` sem CSRF retorna `403`.

### Dia 2 — Back-end .NET 8 + De-Para + Hangfire (5–6h)
- [ ] Configurar EF Core 8 + PostgreSQL + Hangfire (`/hangfire`).
- [ ] Criar `SapCsrfDelegatingHandler` em C# + parser de datas `/Date(timestamp)/`.
- [ ] Implementar **idempotência** (hash SHA-256 do PDF para bloquear reenvio duplicado).
- [ ] Configurar **2 jobs no Hangfire**:
  1. Envio do pedido aprovado via **Deep Insert** para `API_SALES_ORDER_SRV` (com retry e reprocessamento manual).
  2. Job recorrente que cruza `API_MATERIAL_STOCK_SRV` + `API_BATCH_SRV` e grava alertas em `AlertaFefo` (lote vencendo em ≤ 15 dias ou estoque abaixo do mínimo).
- **Critério de Aceite (DoD Dia 2):** Ao enfileirar um pedido de teste, o Hangfire executa `GET X-CSRF-Token` → `POST Deep Insert`, grava o `SapSalesOrderId` e registra o log em `LogIntegracaoSap`.

### Dia 3 — Extrator PDF com IA + 3 Telas em Razor Pages (5–6h)
- [ ] Implementar `PdfAiService` usando `PdfPig` + LLM (com fallback local caso sem API Key) retornando JSON estrito.
- [ ] Cruzar cada item com `DeParaClienteMaterial`; se não existir vínculo ainda, sugerir o `Material` mais próximo por descrição para o usuário confirmar na tela (salvando o novo De-Para no banco).
- [ ] Criar **3 páginas Razor** (Bootstrap 5 + tema Bootswatch + Bootstrap Icons):
  1. **`Index.cshtml` (Upload & Revisão):** Sobe PDF → mostra JSON extraído + De-Para editável → clica em **"Aprovar e Enviar p/ SAP"**.
  2. **`Fila.cshtml` (Monitor & Logs):** Lista pedidos (`PendenteRevisao`, `NaFila`, `Sincronizado`, `Erro`), exibe `SapSalesOrderId` e botão **"Reprocessar"**.
  3. **`Alertas.cshtml` (Monitor FEFO):** Tabela de lotes próximos do vencimento / estoque crítico com badges coloridos.
- **Critério de Aceite (DoD Dia 3):** Fluxo completo clicável no navegador do upload do PDF até aparecer `Sincronizado` na tela `Fila` e visível no `/hangfire`.

### Dia 4 — Docker Final + README Estratégico + Vídeo Demo (3–4h)
- [ ] Garantir que `docker compose up --build` sobe tudo de primeira com 2–3 PDFs de exemplo em `/samples`.
- [ ] Gravar **vídeo demo de 45–60s**: upload do PDF → IA extrai → confirma De-Para → Hangfire envia (`X-CSRF-Token` + Deep Insert) → pedido `Sincronizado` + aba `Alertas FEFO`.
- [ ] Escrever `README.md` com diagrama simples, prints e o posicionamento arquitetural abaixo.
- [ ] Publicar no **LinkedIn** e fixar na seção **Em destaque**.

---

## 4. Empresas que se Encaixam Nessa Ideia

### A. Alimentícias & Bebidas da Região (Foco: Jundiaí, Várzea Paulista e Campo Limpo Paulista)
Empresas onde controle de lotes, validade (FEFO), pedidos B2B e integração com ERP (SAP/TOTVS) são críticos no dia a dia:
- **AD'ORO S/A** *(Várzea Paulista — grande indústria avícola; e-mails mapeados: `vagas@adoro.com.br`, `danielle.silvestre@adoro.com.br`)*
- **Romanato Alimentos** *(Várzea Paulista — `DP4@romanato.com.br`)*
- **Pilão Professional** *(Várzea Paulista — `rh@pilaoprofessional.com.br`)*
- **Coco Leve** *(Campo Limpo Paulista — indústria de alimentos)*
- **Néctar Brix Indústria e Comércio de Sucos** *(Campo Limpo Paulista)*
- **PA Aromatics do Brasil** *(Campo Limpo Paulista)*
- **Casa do Confeiteiro** *(Campo Limpo Paulista — Centro de Distribuição > 6 mil m²)*
- **Bahia Supermercados** *(Campo Limpo Paulista — varejo alimentar)*

### B. Grandes Indústrias & Manufatura da Região (Foco: SAP / TOTVS / Automação de Pedidos e Estoque)
- **AUMOVIO** *(Várzea Paulista / Jundiaí — inclusive já mapeamos o Líder de TI Sistemas Core SAP, Jose Roberto de Faria, e o Supervisor de TI, Sandro Regis Lima!)*
- **KSB Brasil** *(Várzea Paulista — `ksbrh@ksb.com`)*
- **Elekeiroz** *(Várzea Paulista — química, portal Trabalhe Conosco)*
- **KLINGER Brazil** *(Várzea Paulista — `curriculum@klinger.com.br`)*
- **Foxconn Brasil** *(Jundiaí — manufatura eletrônica)*
- **Prensa Jundiaí S/A** *(Campo Limpo Paulista)*
- **Berco**, **PlanMetal**, **DESCH Group**, **Metalúrgica Suprens**, **Zamprogna Usiminas** *(Campo Limpo Paulista)*
- **Cobresul Metais**, **Máquinas Moreno** (`cv@maquinasmoreno.com.br`), **MVL Máquinas Vibratórias** (`contato@mvlmaquinas.com.br`), **INTRAT** (`intrat@intrat.ind.br`) *(Várzea Paulista)*

### C. Consultorias de TI & Empresas de Produto (Brasil — já mapeadas em `recrutadores.xlsx`)
Consultorias que atendem grandes indústrias com projetos de integração ERP/SAP, .NET, Java, Python, React e IA:
- **Minsait (Indra)** — atua forte com SAP, ERP e desenvolvimento de software
- **GFT Technologies** — grandes projetos corporativos, GenAI e integrações
- **Stefanini Brasil** — outsourcing e integrações corporativas
- **Avanade** — ecossistema Microsoft (`.NET`, Azure) + integrações corporativas
- **Capgemini** e **TIVIT** *(com gerentes de TI já mapeados em Jundiaí!)*
- **CI&T**, **act digital**, **MJV Technology & Innovation**, **SysMap Solutions**, **DataEX**, **Kaspper**, **FCamara**, **Evertec**
- **Fagron Technologies**, **Serasa Experian**, **Mercado Livre**, **Itaú Unibanco**, **BTG Pactual**, **Nubank**, **Stone**, **XP Inc.**

---

## 5. Como Apresentar para Chamar Atenção (Sem Parecer Exagero)

### Regra de Transparência e Posicionamento no GitHub (README)
> *"Integração construída seguindo os contratos **OData V2** oficiais do SAP (`/sap/opu/odata/sap/`: `API_SALES_ORDER_SRV` via Deep Insert, `API_PRODUCT_SRV`, `API_BUSINESS_PARTNER`, `API_MATERIAL_STOCK_SRV` e `API_BATCH_SRV` para validade FEFO), com fluxo completo de `X-CSRF-Token: Fetch` validado contra Mock SAP Gateway em Docker (visto que o Sandbox público do SAP Business Accelerator Hub é somente leitura `GET`)."*
>
> *"Cenário-alvo: empresas em **SAP ECC ou S/4HANA On-Premise** sem licenciamento pago do **SAP BTP Document AI (DOX)** que precisam automatizar entrada de pedidos em PDF com De-Para de SKUs."*

### Rascunho de Post para o LinkedIn (quando finalizar)
> **Como eliminar digitação manual de pedidos no SAP usando .NET 8, IA e OData V2 🚀**
>
> Em muitas indústrias, pedidos chegam em PDF por e-mail com os códigos do cliente e alguém precisa digitar tudo manualmente no ERP — gerando retrabalho e risco de erro.
>
> Para resolver esse cenário (comum em ambientes **SAP ECC / S/4HANA On-Premise** sem SAP BTP Document AI), construí um integrador em 4 dias unindo:
> ✅ Leitura automática de PDFs com **IA** + tabela **De-Para (`SKU Cliente ↔ Material SAP`)**
> ✅ Fila resiliente, idempotência e fluxo **`X-CSRF-Token` + Deep Insert OData V2** em **C# (.NET 8) + ASP.NET Core Razor Pages + Hangfire + PostgreSQL**
> ✅ Monitoramento **FEFO** de lotes próximos do vencimento (`API_MATERIAL_STOCK_SRV` + `API_BATCH_SRV`)
> ✅ Mock SAP Gateway isolado em **.NET 8 Minimal API** rodando tudo com 1 comando no Docker
>
> *(Vídeo demo de 45s abaixo + link do código no GitHub)*
>
> Feedbacks de quem atua com integrações, .NET ou SAP são muito bem-vindos!
