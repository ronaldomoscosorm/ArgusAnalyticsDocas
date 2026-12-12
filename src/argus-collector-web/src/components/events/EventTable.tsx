import { Fragment, useState } from "react";
import { ChevronDown, ChevronRight, FileCode2 } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { RawMessageDialog } from "@/components/events/RawMessageDialog";
import { formatUtcBR } from "@/lib/dateBR";
import type { MetadataEvent, PropertyOperation } from "@/lib/types";

const operationLabel: Record<PropertyOperation, string> = {
  Initialized: "Initialized",
  Changed: "Changed",
  Deleted: "Deleted",
  Absent: "ausente",
  Unknown: "desconhecida",
};

/** Tópico sem o prefixo do Object Analytics, para caber na tabela. */
const shortTopic = (topic: string | null) => topic?.replace("tnsaxis:CameraApplicationPlatform/ObjectAnalytics/", "OA/") ?? "—";

/** Tabela de eventos com itens Source/Key/Data expansíveis e acesso ao original. */
export const EventTable = ({ events }: { events: MetadataEvent[] }) => {
  const [expanded, setExpanded] = useState<Set<number>>(new Set());
  const [raw, setRaw] = useState<number | null>(null);

  const toggle = (id: number) => setExpanded((prev) => {
    const next = new Set(prev);
    if (next.has(id)) next.delete(id); else next.add(id);
    return next;
  });

  if (events.length === 0) return <p className="py-4 text-sm text-muted-foreground">Nenhum evento.</p>;

  return (
    <>
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead className="w-8" />
            <TableHead>Recebido</TableHead>
            <TableHead>Horário da câmera</TableHead>
            <TableHead>Tópico</TableHead>
            <TableHead>Cenário</TableHead>
            <TableHead>Doca</TableHead>
            <TableHead>Operação</TableHead>
            <TableHead>Dados</TableHead>
            <TableHead className="text-right">Original</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {events.map((e) => {
            const open = expanded.has(e.id);
            const data = e.items.filter((i) => i.group === "Data" && !i.isElementItem);
            return (
              <Fragment key={e.id}>
                <TableRow className="cursor-pointer" onClick={() => toggle(e.id)}>
                  <TableCell>{open ? <ChevronDown className="h-4 w-4" /> : <ChevronRight className="h-4 w-4" />}</TableCell>
                  <TableCell className="whitespace-nowrap text-xs">{formatUtcBR(e.receivedAtUtc)}</TableCell>
                  <TableCell className="whitespace-nowrap text-xs" title={e.cameraTimeRaw ?? undefined}>{formatUtcBR(e.cameraTimeUtc)}</TableCell>
                  <TableCell className="max-w-xs truncate font-mono text-xs" title={e.topic ?? undefined}>{shortTopic(e.topic)}</TableCell>
                  <TableCell>{e.scenarioKey ?? "—"}</TableCell>
                  <TableCell>{e.dockCode ?? <span className="text-muted-foreground">—</span>}</TableCell>
                  <TableCell className={e.operation === "Initialized" ? "text-sky-700" : e.operation === "Changed" ? "font-medium" : "text-muted-foreground"}>
                    {operationLabel[e.operation]}
                  </TableCell>
                  <TableCell className="max-w-sm truncate font-mono text-xs">
                    {data.map((i) => `${i.name}=${i.value ?? "∅"}`).join("  ")}
                  </TableCell>
                  <TableCell className="text-right">
                    <Button size="icon" variant="ghost" title="Ver mensagem original" onClick={(ev) => { ev.stopPropagation(); setRaw(e.rawMessageId); }}>
                      <FileCode2 className="h-4 w-4" />
                    </Button>
                  </TableCell>
                </TableRow>
                {open && (
                  <TableRow className="bg-muted/40 hover:bg-muted/40">
                    <TableCell />
                    <TableCell colSpan={8} className="py-3">
                      <div className="mb-2 grid gap-1 text-xs sm:grid-cols-2">
                        <div><span className="text-muted-foreground">Tópico original:</span> <span className="font-mono">{e.topicRaw}</span></div>
                        <div><span className="text-muted-foreground">UtcTime original:</span> <span className="font-mono">{e.cameraTimeRaw ?? "—"}</span></div>
                        <div><span className="text-muted-foreground">PropertyOperation original:</span> <span className="font-mono">{e.operationRaw ?? "(ausente)"}</span></div>
                        <div><span className="text-muted-foreground">Mensagem / índice:</span> {e.rawMessageId} / {e.notificationIndex}</div>
                      </div>
                      <table className="w-full text-xs">
                        <thead><tr className="text-left text-muted-foreground"><th className="w-20 font-medium">Grupo</th><th className="w-48 font-medium">Nome</th><th className="font-medium">Valor</th></tr></thead>
                        <tbody>
                          {e.items.map((i) => (
                            <tr key={`${i.group}-${i.ordinal}`} className="align-top">
                              <td>{i.group}</td>
                              <td className="font-mono">{i.name}</td>
                              <td className="break-all font-mono">{i.value === null ? <span className="text-muted-foreground">(sem Value)</span> : i.value === "" ? <span className="text-muted-foreground">(vazio)</span> : i.value.length > 300 ? `${i.value.slice(0, 300)}… (${i.value.length} caracteres)` : i.value}</td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </TableCell>
                  </TableRow>
                )}
              </Fragment>
            );
          })}
        </TableBody>
      </Table>
      <RawMessageDialog rawMessageId={raw} onClose={() => setRaw(null)} />
    </>
  );
};
