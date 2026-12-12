import { useQuery } from "@tanstack/react-query";
import { Download, FileArchive, FileJson, FileSpreadsheet } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle, DialogTrigger } from "@/components/ui/dialog";
import { ErrorAlert, Loading } from "@/components/common/Feedback";
import { collectorApi } from "@/lib/collectorApi";
import { formatBytes, formatNumber } from "@/lib/dateBR";
import type { EventFilters, ExportFormat } from "@/lib/types";
import { useState } from "react";

type Option = { format: ExportFormat; title: string; icon: typeof FileJson; count: (s: { events: number; rawMessages: number }) => number; unit: string; detail: string };

const OPTIONS: Option[] = [
  {
    format: "jsonl", title: "JSONL", icon: FileJson, count: (s) => s.events, unit: "evento(s)",
    detail: "Uma linha por evento, com UtcTime, tópico e operação originais e os itens Source/Key/Data na ordem recebida.",
  },
  {
    format: "csv", title: "CSV", icon: FileSpreadsheet, count: (s) => s.events, unit: "evento(s)",
    detail: "Separador ponto e vírgula, UTF-8. Valores iniciados por = + - @ ganham um apóstrofo para não virarem fórmula; o valor original está no JSONL.",
  },
  {
    format: "raw-zip", title: "XML original (ZIP)", icon: FileArchive, count: (s) => s.rawMessages, unit: "mensagem(ns)",
    detail: "Um arquivo por mensagem com os bytes exatamente como recebidos, mais manifest.json com SHA-256.",
  },
];

/** Exportação dos eventos filtrados. Mostra as quantidades antes do download. */
export const ExportDialog = ({ filters }: { filters: EventFilters }) => {
  const [open, setOpen] = useState(false);
  const exportFilters: EventFilters = { ...filters, page: undefined, pageSize: undefined };
  const summary = useQuery({
    queryKey: ["export-summary", exportFilters],
    queryFn: () => collectorApi.exportSummary(exportFilters),
    enabled: open,
    staleTime: 0,
  });

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogTrigger asChild>
        <Button variant="outline" size="sm"><Download className="mr-1 h-4 w-4" />Exportar</Button>
      </DialogTrigger>
      <DialogContent className="max-w-xl">
        <DialogHeader>
          <DialogTitle>Exportar resultado filtrado</DialogTitle>
          <DialogDescription>
            Todos os registros dos filtros aplicados, sem paginação. Quantidades no momento desta consulta; o que chegar
            durante o download fica de fora. Arquivos exportados não são apagados pela retenção.
          </DialogDescription>
        </DialogHeader>
        {summary.isLoading && <Loading />}
        {summary.error && <ErrorAlert error={summary.error} />}
        {summary.data && (
          <div className="space-y-3">
            {OPTIONS.map((o) => {
              const count = o.count(summary.data);
              return (
                <div key={o.format} className="flex items-start gap-3 rounded-md border p-3">
                  <o.icon className="mt-0.5 h-5 w-5 shrink-0 text-muted-foreground" />
                  <div className="min-w-0 flex-1">
                    <div className="font-medium">
                      {o.title} <span className="text-sm font-normal text-muted-foreground">· {formatNumber(count)} {o.unit}
                        {o.format === "raw-zip" && ` · ${formatBytes(summary.data.rawPayloadBytes)} sem compressão`}</span>
                    </div>
                    <p className="text-xs text-muted-foreground">{o.detail}</p>
                    {o.format === "raw-zip" && (
                      <p className="mt-1 text-xs text-amber-700">
                        {summary.data.rawSelectedByEvents
                          ? "Com filtro de cenário, tópico, operação ou horário da câmera: entram as mensagens com ao menos um evento filtrado, cada uma inteira (pode conter outros eventos)."
                          : "Entram todas as mensagens da sessão/câmera/período, inclusive as que não puderam ser interpretadas."}
                      </p>
                    )}
                  </div>
                  <Button asChild size="sm" disabled={count === 0} variant={count === 0 ? "outline" : "default"}>
                    {count === 0
                      ? <span aria-disabled className="pointer-events-none opacity-50">Baixar</span>
                      : <a href={collectorApi.exportUrl(o.format, exportFilters)} download>Baixar</a>}
                  </Button>
                </div>
              );
            })}
          </div>
        )}
      </DialogContent>
    </Dialog>
  );
};
