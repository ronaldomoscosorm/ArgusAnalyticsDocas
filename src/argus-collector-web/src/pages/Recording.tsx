import { useState } from "react";
import { Controller, useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { Loader2, PlayCircle, Settings2, Trash2 } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ErrorAlert, Loading, PageHeader } from "@/components/common/Feedback";
import { useRecording, useRecordingActions } from "@/hooks/useRecording";
import { formatUtcBR } from "@/lib/dateBR";
import type { DockRecordingView, RecordingOverview } from "@/lib/types";

const states: Record<DockRecordingView["state"], { label: string; variant: "default" | "destructive" | "outline" | "secondary" }> = {
  Disabled: { label: "desligado", variant: "outline" },
  Idle: { label: "aguardando caminhão", variant: "secondary" },
  Active: { label: "gravando", variant: "default" },
  Failed: { label: "com falha", variant: "destructive" },
};

const schema = z.object({
  cameraId: z.string().min(1, "Escolha a câmera."),
  port: z.coerce.number().int("Use um número inteiro.").min(1, "De 1 a 64.").max(64, "De 1 a 64."),
  enabled: z.boolean(),
});
type Form = z.infer<typeof schema>;

const FieldError = ({ message }: { message?: string }) => (message ? <p className="text-xs text-destructive">{message}</p> : null);

const RecordingForm = ({ dock, overview, onClose }: { dock: DockRecordingView; overview: RecordingOverview; onClose: () => void }) => {
  const actions = useRecordingActions();
  const form = useForm<Form>({
    resolver: zodResolver(schema),
    defaultValues: {
      cameraId: String(dock.options?.cameraId ?? overview.cameras[0]?.cameraId ?? ""),
      port: dock.options?.port ?? 1,
      enabled: dock.options?.enabled ?? true,
    },
  });
  const errors = form.formState.errors;
  const submit = form.handleSubmit((v) => actions.save.mutate(
    { dockCode: dock.dockCode, cameraId: Number(v.cameraId), port: v.port, enabled: v.enabled },
    { onSuccess: onClose },
  ));

  return (
    <form className="space-y-4" onSubmit={submit} noValidate>
      <div className="space-y-1.5">
        <Label htmlFor="rec-camera">Câmera</Label>
        <Controller control={form.control} name="cameraId" render={({ field }) => (
          <Select value={field.value} onValueChange={field.onChange}>
            <SelectTrigger id="rec-camera"><SelectValue placeholder="Escolha" /></SelectTrigger>
            <SelectContent>{overview.cameras.map((c) => <SelectItem key={c.cameraId} value={String(c.cameraId)}>{c.name} ({c.host})</SelectItem>)}</SelectContent>
          </Select>
        )} />
        <FieldError message={errors.cameraId?.message} />
        {!errors.cameraId && <p className="text-xs text-muted-foreground">Normalmente a própria câmera da doca, já cadastrada com credencial.</p>}
      </div>
      <div className="space-y-1.5">
        <Label htmlFor="rec-port">Entrada virtual</Label>
        <Input id="rec-port" type="number" min={1} max={64} {...form.register("port")} />
        <FieldError message={errors.port?.message} />
        {!errors.port && <p className="text-xs text-muted-foreground">Use o mesmo número na regra do AXIS Camera Station. Cada doca precisa de uma entrada diferente.</p>}
      </div>
      <div className="flex items-center gap-2">
        <Controller control={form.control} name="enabled" render={({ field }) => (
          <Checkbox id="rec-enabled" checked={field.value} onCheckedChange={(v) => field.onChange(v === true)} />
        )} />
        <Label htmlFor="rec-enabled">Ligar a entrada enquanto houver caminhão na doca</Label>
      </div>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onClose}>Cancelar</Button>
        <Button type="submit" disabled={actions.save.isPending}>
          {actions.save.isPending && <Loader2 className="mr-2 h-4 w-4 animate-spin" />} Salvar
        </Button>
      </DialogFooter>
    </form>
  );
};

const Recording = () => {
  const recording = useRecording();
  const actions = useRecordingActions();
  const [editing, setEditing] = useState<DockRecordingView | null>(null);
  const [removing, setRemoving] = useState<DockRecordingView | null>(null);
  const data = recording.data;

  return (
    <>
      <PageHeader title="Gravação"
        description="Liga uma entrada virtual da câmera enquanto a doca tem caminhão, para o AXIS Camera Station gravar a permanência inteira, mesmo com as quedas de detecção. A gravação por movimento continua como está." />

      {recording.isLoading && <Loading />}
      {recording.error && <ErrorAlert error={recording.error} />}
      {data && (
        <>
          <Card className="mb-6">
            <CardHeader>
              <CardTitle className="text-base">Docas</CardTitle>
              <CardDescription>
                O coletor liga a entrada quando a permanência começa (a partir de 30 s de presença) e a desliga quando ela termina, depois da tolerância
                de quedas. Enquanto a doca segue ocupada, religa a cada {data.refreshIntervalSeconds} s com prazo de {data.holdSeconds} s: se o coletor parar,
                a câmera desliga a entrada sozinha ao fim do prazo.
              </CardDescription>
            </CardHeader>
            <CardContent>
              {data.docks.length === 0 ? (
                <p className="py-4 text-sm text-muted-foreground">Nenhuma doca vinculada. Vincule um cenário a uma doca em Docas.</p>
              ) : (
                <Table>
                  <TableHeader>
                    <TableRow><TableHead>Doca</TableHead><TableHead>Situação</TableHead><TableHead>Câmera e entrada</TableHead><TableHead>Sinal</TableHead><TableHead /></TableRow>
                  </TableHeader>
                  <TableBody>
                    {data.docks.map((d) => (
                      <TableRow key={d.dockCode}>
                        <TableCell className="font-medium">{d.dockCode}</TableCell>
                        <TableCell>{d.situation}{d.occupied && <span className="text-muted-foreground"> · com caminhão</span>}</TableCell>
                        <TableCell>{d.options ? `${d.cameraName ?? `Câmera ${d.options.cameraId}`} · entrada ${d.options.port}` : <span className="text-muted-foreground">não configurado</span>}</TableCell>
                        <TableCell>
                          <Badge variant={states[d.state].variant}>{d.testUntilUtc ? "em teste" : states[d.state].label}</Badge>
                          {d.activeSinceUtc && <p className="mt-1 text-xs text-muted-foreground">desde {formatUtcBR(d.activeSinceUtc)}</p>}
                          {d.lastError && <p className="mt-1 max-w-md text-xs text-destructive">{d.lastError}</p>}
                          {d.nextAttemptUtc && <p className="text-xs text-muted-foreground">nova tentativa às {formatUtcBR(d.nextAttemptUtc)}</p>}
                        </TableCell>
                        <TableCell className="whitespace-nowrap text-right">
                          <Button variant="ghost" size="sm" onClick={() => setEditing(d)} disabled={data.cameras.length === 0} aria-label={`Configurar a doca ${d.dockCode}`}>
                            <Settings2 className="mr-1 h-4 w-4" /> Configurar
                          </Button>
                          {d.options && <>
                            <Button variant="ghost" size="sm" disabled={actions.test.isPending} onClick={() => actions.test.mutate(d.dockCode)} aria-label={`Testar a doca ${d.dockCode}`}>
                              <PlayCircle className="mr-1 h-4 w-4" /> Testar
                            </Button>
                            <Button variant="ghost" size="sm" className="text-destructive" onClick={() => setRemoving(d)} aria-label={`Remover a doca ${d.dockCode}`}>
                              <Trash2 className="h-4 w-4" />
                            </Button>
                          </>}
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              )}
              {data.cameras.length === 0 && <p className="pt-3 text-sm text-muted-foreground">Cadastre a câmera da doca em Câmeras antes de configurar.</p>}
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle className="text-base">No AXIS Camera Station</CardTitle>
              <CardDescription>Crie uma regra de ação que grave enquanto a entrada virtual estiver ligada.</CardDescription>
            </CardHeader>
            <CardContent>
              <ol className="list-decimal space-y-1 pl-5 text-sm">
                <li>Configuration &gt; Recording and events &gt; Action rules &gt; New.</li>
                <li>Em Triggers, Add &gt; Device event: escolha a câmera e o evento Virtual input, com a mesma entrada configurada aqui, no estado ativo.</li>
                <li>Em Actions, Add &gt; Record: escolha a câmera e o perfil, com pré-buffer de 30 s (o sinal liga 30 s depois da chegada) e pós-buffer de 10 s.</li>
                <li>Deixe o horário sempre ativo e salve. A regra de gravação por movimento continua valendo ao mesmo tempo.</li>
                <li>Volte aqui e use Testar: a gravação deve aparecer no Camera Station por cerca de {data.testSeconds} s.</li>
              </ol>
            </CardContent>
          </Card>
        </>
      )}

      <Dialog open={editing !== null} onOpenChange={(o) => { if (!o) setEditing(null); }}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Sinal de gravação da doca {editing?.dockCode}</DialogTitle>
            <DialogDescription>Câmera e entrada virtual que o coletor liga enquanto houver caminhão.</DialogDescription>
          </DialogHeader>
          {editing && data && <RecordingForm dock={editing} overview={data} onClose={() => setEditing(null)} />}
        </DialogContent>
      </Dialog>

      <Dialog open={removing !== null} onOpenChange={(o) => { if (!o) setRemoving(null); }}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Remover o sinal de gravação da doca {removing?.dockCode}?</DialogTitle>
            <DialogDescription>Se a entrada estiver ligada, o coletor a desliga antes. A regra do AXIS Camera Station não é alterada.</DialogDescription>
          </DialogHeader>
          <DialogFooter>
            <Button variant="outline" onClick={() => setRemoving(null)}>Cancelar</Button>
            <Button variant="destructive" disabled={actions.remove.isPending}
              onClick={() => removing && actions.remove.mutate(removing.dockCode, { onSuccess: () => setRemoving(null) })}>Remover</Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );
};

export default Recording;
