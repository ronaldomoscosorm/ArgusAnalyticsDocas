# Coletor de Metadados AXIS

Aplicação web argus-collector-web — _Powered by R&M Tecnologia_.

Stack: Vite 5 · React 18 · TypeScript · Tailwind · shadcn/ui · TanStack Query · react-router-dom · react-hook-form · vitest.

## Pré-requisitos

- Node.js 20+ ou Bun 1.1+
- Serviço ArgusMetadataCollector rodando (API em `http://127.0.0.1:5080`)

## Setup

```bash
bun install        # ou: npm install
cp .env.example .env.local
# edite .env.local com os valores reais
bun run dev        # ou: npm run dev
```

A app sobe em `http://127.0.0.1:8080` e encaminha `/api` e `/swagger` para o serviço.

Em produção não há servidor separado: `bun run build` gera os arquivos em `../ArgusMetadataCollector/wwwroot`, que o serviço publica e serve em `http://127.0.0.1:5080`.

## Scripts

| Comando | O que faz |
|---|---|
| `bun run dev` | Servidor de desenvolvimento com HMR |
| `bun run build` | Build de produção em `../ArgusMetadataCollector/wwwroot` |
| `bun run preview` | Serve o build local para testes |
| `bun run lint` | ESLint em todo o código |
| `bun run test` | Testes unitários (vitest) uma vez |
| `bun run test:watch` | Testes em watch mode |

## Estrutura

```
src/
├── assets/              imagens, logos (cliente + rmtecho)
├── components/
│   ├── layout/          AppHeader, AppFooter, AppLayout
│   └── ui/              shadcn/ui (gerado on-demand)
├── hooks/               hooks customizados
├── lib/
│   ├── apiClient.ts     wrapper de fetch com ApiResponse<T>
│   ├── branding.ts      config visual do cliente
│   ├── dateBR.ts        formatação de data pt-BR
│   └── utils.ts         cn helper para Tailwind
├── pages/               telas (Index, NotFound, ...)
└── test/                setup do vitest
```

## Customização visual

Toda a marca passa por `src/lib/branding.ts` + `.env.local` + `src/index.css`. Veja
o cabeçalho desses arquivos para o que cada um controla.

**Não remova** o "Powered by R&M Tecnologia" do footer — é a contrapartida pelo
uso do esqueleto.

## Adicionar componentes shadcn/ui

```bash
bunx shadcn@latest add button
bunx shadcn@latest add card dialog form input label table toast
```

Os componentes vão para `src/components/ui/`.
