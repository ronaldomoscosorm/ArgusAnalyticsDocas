import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { Loader2, Palette, PlugZap, RefreshCw, Settings2, Square, Trash2 } from "lucide-react";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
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
import { collectorApi } from "@/lib/collectorApi";
import { formatUtcBR } from "@/lib/dateBR";
import type { DockSignalView, SignalOptions, SignalOverview } from "@/lib/types";

const states: Record<DockSignalView["state"], { label: string; variant: "default" | "destructive" | "outline" | "secondary" }> = {
  Disabled: { label: "desligado", variant: "outline" },
  Pending: { label: "aguardando envio", variant: "secondary" },
  Updated: { label: "atualizado", variant: "default" },
  Failed: { label: "com falha", variant: "destructive" },
};

/** Cor aproximada da situação, só para a tela. */
const swatch: Record<string, string> = {
  Livre: "bg-green-500", Amarelo: "bg-yellow-400", Laranja: "bg-orange-500", Vermelho: "bg-red-600", Roxo: "bg-purple-600",
  "Sem dados": "bg-slate-400", Desativada: "bg-slate-200",
};

const defaults = (levels: string[], cameraId: number): SignalOptions => ({
  cameraId, enabled: true, freeProfile: "Verde fixo", noDataProfile: "Verde fixo",
  levelProfiles: Object.fromEntries(levels.map((l) => [l, `${l} fixo`])),
});

const ProfileInput = ({ id, label, value, profiles, placeholder, onChange }: {
  id: string; label: string; value: string; profiles: string[]; placeholder?: string; onChange: (v: string) => void;
}) => {
  const missing = value.trim() !== "" && profiles.length > 0 && !profiles.includes(value.trim());
  return (
    <div className="space-y-1.5">
      <Label htmlFor={id}>{label}</Label>
      <Input id={id} list="signal-profiles" maxLength={100} placeholder={placeholder} value={value} onChange={(e) => onChange(e.target.value)} />
      {missing && <p className="text-xs text-destructive">Este perfil não existe no aparelho.</p>}
    </div>
  );
};

const SignalForm = ({ dock, overview, onClose }: { dock: DockSignalView; overview: SignalOverview; onClose: () => void }) => {
  const qc = useQueryClient();
  const [options, setOptions] = useState<SignalOptions>(() => {
    const base = dock.options ?? defaults(overview.levels, overview.devices[0]?.cameraId ?? 0);
    return { ...base, levelProfiles: { ...Object.fromEntries(overview.levels.map((l) => [l, `${l} fixo`])), ...base.levelProfiles } };
  });
  const profiles = useMutation({ mutationFn: () => collectorApi.signalProfiles(options.cameraId) });
  const save = useMutation({
    mutationFn: () => collectorApi.updateSignal(dock.dockCode, { ...options, noDataProfile: options.noDataProfile?.trim() ? options.noDataProfile : null }),
    onSuccess: (r) => {
      toast.success(r.message);
      if (r.data) qc.setQueryData(["signals"], r.data);
      onClose();
    },
  });
  const known = profiles.data ?? [];
  const set = (patch: Partial<SignalOptions>) => setOptions({ ...options, ...patch });

  if (overview.devices.length === 0)
    return (
      <Alert>
        <AlertTitle>Nenhum sinalizador cadastrado</AlertTitle>
        <AlertDescription>Cadastre o aparelho na tela Câmeras com o tipo Sinalizador (endereço, credencial e certificado) e volte aqui.</AlertDescription>
      </Alert>
    );

  return (
    <>
      <div className="space-y-5">
        <datalist id="signal-profiles">{known.map((p) => <option key={p} value={p} />)}</datalist>
        <div className="grid gap-4 sm:grid-cols-[1fr_auto] sm:items-end">
          <div className="space-y-1.5">
            <Label htmlFor="signal-device">Aparelho</Label>
            <Select value={String(options.cameraId)} onValueChange={(v) => { set({ cameraId: Number(v) }); profiles.reset(); }}>
              <SelectTrigger id="signal-device"><SelectValue placeholder="Escolha o aparelho" /></SelectTrigger>
              <SelectContent>
                {overview.devices.map((d) => <SelectItem key={d.cameraId} value={String(d.cameraId)}>{d.name} · {d.host}</SelectItem>)}
              </SelectContent>
            </Select>
          </div>
          <Button variant="outline" disabled={!options.cameraId || profiles.isPending} onClick={() => profiles.mutate()}>
            {profiles.isPending ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <RefreshCw className="mr-1 h-4 w-4" />}Ler perfis do aparelho
          </Button>
        </div>
        {profiles.error && <ErrorAlert error={profiles.error} title="Consulta ao aparelho falhou" />}
        {profiles.data && (
          <p className="text-xs text-muted-foreground">
            {known.length === 0 ? "O aparelho não tem perfis cadastrados." : `Perfis no aparelho: ${known.join(", ")}.`}
          </p>
        )}

        <div className="grid gap-4 sm:grid-cols-2">
          <ProfileInput id="signal-free" label="Doca livre" value={options.freeProfile} profiles={known} onChange={(freeProfile) => set({ freeProfile })} />
          {overview.levels.map((level) => (
            <ProfileInput key={level} id={`signal-${level}`} label={`Faixa ${level}`} value={options.levelProfiles[level] ?? ""} profiles={known}
              placeholder={`${level} fixo`} onChange={(v) => set({ levelProfiles: { ...options.levelProfiles, [level]: v } })} />
          ))}
          <ProfileInput id="signal-nodata" label="Sem dados" value={options.noDataProfile ?? ""} profiles={known} placeholder="vazio = apagar"
            onChange={(noDataProfile) => set({ noDataProfile })} />
        </div>
        <p className="text-xs text-muted-foreground">
          Doca desativada apaga a luz. “Sem dados” vale quando a coleta da câmera da doca para ou é interrompida:
          com o perfil verde, a luz indica livre mesmo que haja veículo na doca.
        </p>

        <div className="flex items-center gap-2">
          <Checkbox id="signal-enabled" checked={options.enabled} onCheckedChange={(v) => set({ enabled: v === true })} />
          <Label htmlFor="signal-enabled">Ligado</Label>
        </div>
        {save.error && <ErrorAlert error={save.error} title="Não foi salvo" />}
      </div>
      <DialogFooter className="mt-4">
        <Button variant="ghost" onClick={onClose}>Cancelar</Button>
        <Button disabled={!options.cameraId || !options.freeProfile.trim() || save.isPending} onClick={() => save.mutate()}>
          {save.isPending && <Loader2 className="mr-1 h-4 w-4 animate-spin" />}Salvar
        </Button>
      </DialogFooter>
    </>
  );
};

/** Sinalizadores luminosos das docas (ex.: Axis D4200-VE). */
const Signals = () => {
  const qc = useQueryClient();
  const overview = useQuery({
    queryKey: ["signals"], queryFn: collectorApi.signals,
    refetchInterval: (q) => (q.state.data?.docks.some((d) => d.demo) ? 1000 : 3000),
  });
  const [editing, setEditing] = useState<DockSignalView | null>(null);
  const refresh = () => qc.invalidateQueries({ queryKey: ["signals"] });
  const test = useMutation({ mutationFn: collectorApi.testSignal, onSuccess: (r) => toast.success(r.message), onSettled: refresh });
  const startDemo = useMutation({
    mutationFn: collectorApi.startSignalDemo,
    onSuccess: (r) => { toast.success(r.message); if (r.data) qc.setQueryData(["signals"], r.data); },
  });
  const stopDemo = useMutation({
    mutationFn: collectorApi.stopSignalDemo,
    onSuccess: (r) => { toast.success(r.message); if (r.data) qc.setQueryData(["signals"], r.data); },
  });
  const remove = useMutation({
    mutationFn: collectorApi.removeSignal,
    onSuccess: (r) => { toast.success(r.message); if (r.data) qc.setQueryData(["signals"], r.data); },
  });

  if (overview.isLoading) return <Loading />;
  if (!overview.data) return <ErrorAlert error={overview.error} />;
  const o = overview.data;

  return (
    <>
      <PageHeader title="Sinalizadores" description="Acende no sinalizador de cada doca (ex.: Axis D4200-VE) a cor da faixa atual da permanência." />
      <div className="space-y-6">
        {overview.error && <ErrorAlert error={overview.error} title="Sem atualização" />}
        <Card>
          <CardHeader>
            <CardTitle className="text-base">Docas</CardTitle>
            <CardDescription>
              Os perfis de cor são criados no próprio aparelho; aqui se escolhe qual acender em cada situação. O aparelho é cadastrado em Câmeras
              com o tipo Sinalizador e um usuário com permissão para sirene e luz. A cor é conferida a cada minuto e reenviada se o aparelho reiniciar.
            </CardDescription>
          </CardHeader>
          <CardContent>
            {(test.error || startDemo.error || remove.error) && (
              <div className="mb-4">
                <ErrorAlert error={test.error ?? startDemo.error ?? remove.error}
                  title={test.error ? "Teste do sinalizador falhou" : startDemo.error ? "Teste de cores não iniciado" : "Não foi removido"} />
              </div>
            )}
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Doca</TableHead>
                  <TableHead>Situação</TableHead>
                  <TableHead>Aparelho</TableHead>
                  <TableHead>Perfil</TableHead>
                  <TableHead>Envio</TableHead>
                  <TableHead />
                </TableRow>
              </TableHeader>
              <TableBody>
                {o.docks.length === 0 && <TableRow><TableCell colSpan={6} className="py-6 text-center text-muted-foreground">Nenhuma doca com cenário vinculado. Cadastre o vínculo na tela Docas.</TableCell></TableRow>}
                {o.docks.map((d) => (
                  <TableRow key={d.dockCode}>
                    <TableCell className="font-medium">{d.dockCode}</TableCell>
                    <TableCell>
                      <span className="inline-flex items-center gap-2">
                        <span className={`h-3 w-3 rounded-full ${swatch[d.situation] ?? "bg-slate-400"}`} />{d.situation}
                      </span>
                    </TableCell>
                    <TableCell>{d.options ? d.deviceName ?? `aparelho ${d.options.cameraId}` : <span className="text-muted-foreground">—</span>}</TableCell>
                    <TableCell>
                      {d.demo ? (
                        <div className="space-y-1 rounded border border-dashed p-2 text-sm">
                          <p className="text-xs font-medium uppercase text-muted-foreground">Teste de cores · {d.demo.step} de {d.demo.steps}</p>
                          <p className="font-medium">Deve estar aceso: {d.demo.profile}</p>
                          <p className="text-xs text-muted-foreground">{d.demo.profiles.map((p, i) => (i + 1 === d.demo!.step ? `[${p}]` : p)).join(" → ")}</p>
                          <p className="text-xs text-muted-foreground">Volta à cor real às {formatUtcBR(d.demo.endsAtUtc)}.</p>
                        </div>
                      ) : d.options ? (
                        <div className="space-y-0.5 text-sm">
                          <p>{d.desiredProfile ?? <span className="text-muted-foreground">apagado</span>}</p>
                          {d.appliedProfile !== d.desiredProfile && (
                            <p className="text-xs text-muted-foreground">aceso agora: {d.appliedProfile ?? "nenhum"}</p>
                          )}
                        </div>
                      ) : <span className="text-muted-foreground">sem sinalizador</span>}
                    </TableCell>
                    <TableCell>
                      {d.options && (
                        <div className="space-y-1">
                          <Badge variant={states[d.state].variant}>{states[d.state].label}</Badge>
                          {d.lastError && <p className="max-w-xs text-xs text-destructive">{d.lastError}</p>}
                          {d.nextAttemptUtc && <p className="text-xs text-muted-foreground">Nova tentativa: {formatUtcBR(d.nextAttemptUtc)}</p>}
                          {!d.lastError && d.appliedAtUtc && <p className="text-xs text-muted-foreground">Desde: {formatUtcBR(d.appliedAtUtc)}</p>}
                        </div>
                      )}
                    </TableCell>
                    <TableCell>
                      <div className="flex justify-end gap-2">
                        {d.options && (d.demo ? (
                          <Button size="sm" variant="outline" disabled={stopDemo.isPending} onClick={() => stopDemo.mutate(d.dockCode)}>
                            <Square className="mr-1 h-4 w-4" />Parar teste
                          </Button>
                        ) : (
                          <Button size="sm" variant="outline" disabled={startDemo.isPending} onClick={() => startDemo.mutate(d.dockCode)}
                            title="Acende cada perfil configurado em sequência e volta à cor real">
                            {startDemo.isPending && startDemo.variables === d.dockCode ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <Palette className="mr-1 h-4 w-4" />}Testar cores
                          </Button>
                        ))}
                        {d.options && (
                          <Button size="sm" variant="outline" disabled={test.isPending} onClick={() => test.mutate(d.dockCode)}>
                            {test.isPending && test.variables === d.dockCode ? <Loader2 className="mr-1 h-4 w-4 animate-spin" /> : <PlugZap className="mr-1 h-4 w-4" />}Testar
                          </Button>
                        )}
                        {d.options && !d.options.enabled && !d.appliedProfile && (
                          <Button size="sm" variant="ghost" className="text-destructive" disabled={remove.isPending} onClick={() => remove.mutate(d.dockCode)}>
                            <Trash2 className="mr-1 h-4 w-4" />Remover
                          </Button>
                        )}
                        <Button size="sm" onClick={() => setEditing(d)}><Settings2 className="mr-1 h-4 w-4" />Configurar</Button>
                      </div>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </CardContent>
        </Card>
      </div>
      <Dialog open={!!editing} onOpenChange={(v) => !v && setEditing(null)}>
        <DialogContent className="max-h-[90vh] max-w-2xl overflow-y-auto">
          <DialogHeader>
            <DialogTitle>Sinalizador da doca {editing?.dockCode}</DialogTitle>
            <DialogDescription>Escolha o aparelho e o perfil de cada situação, com os nomes exatos cadastrados nele.</DialogDescription>
          </DialogHeader>
          {editing && <SignalForm key={editing.dockCode} dock={editing} overview={o} onClose={() => setEditing(null)} />}
        </DialogContent>
      </Dialog>
    </>
  );
};

export default Signals;
