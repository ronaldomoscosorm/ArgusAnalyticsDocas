import { useEffect, useMemo, useRef, useState } from "react";
import { Controller, useFieldArray, useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { CloudOff, Loader2, Pencil, Plus, Trash2 } from "lucide-react";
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
import { useShiftActions, useShifts } from "@/hooks/useShifts";
import { formatUtcBR } from "@/lib/dateBR";
import type { ShiftAssignment, ShiftConfigVersion, ShiftConfigView, ShiftDefinition, ShiftMode } from "@/lib/types";

const NEW = "new";
const MODES: { value: ShiftMode; label: string; hint: string }[] = [
  { value: "Alternate", label: "Revezam", hint: "As turmas se alternam em ciclo fixo a partir da data de referência." },
  { value: "Together", label: "Trabalham juntas", hint: "Todas as turmas do turno trabalham todos os dias." },
  { value: "Manual", label: "Informada dia a dia", hint: "Sem padrão: a turma é informada em cada dia, na escala abaixo." },
];
const ACTIONS: Record<string, string> = {
  "config-saved": "Configuração gravada", "config-deleted": "Configuração excluída",
  "override-saved": "Ajuste de um dia gravado", "override-deleted": "Ajuste de um dia removido",
};

/** yyyy-MM-dd → dd/MM/yyyy, sem passar por fuso. */
const formatDay = (iso: string): string => iso.split("-").reverse().join("/");
const weekday = (iso: string) => new Intl.DateTimeFormat("pt-BR", { weekday: "short", timeZone: "UTC" }).format(new Date(`${iso}T00:00:00Z`));
/** Hoje no horário de Brasília, yyyy-MM-dd. */
const todayBR = () => new Intl.DateTimeFormat("en-CA", { timeZone: "America/Sao_Paulo" }).format(new Date());
const splitTeams = (text: string) => text.split(",").map((t) => t.trim()).filter(Boolean);

const shiftSchema = z.object({
  code: z.string().trim().min(1, "Informe o código.").max(10, "Até 10 caracteres.").regex(/^\S+$/, "Sem espaços."),
  name: z.string().trim().min(1, "Informe o nome.").max(60),
  start: z.string().regex(/^([01]\d|2[0-3]):[0-5]\d$/, "Use HH:mm."),
  teams: z.string().refine((v) => splitTeams(v).length > 0, "Informe ao menos uma turma."),
  mode: z.enum(["Alternate", "Together", "Manual"]),
  referenceDate: z.string(),
  daysPerTeam: z.coerce.number().int().min(1, "Mínimo 1.").max(31, "Máximo 31."),
}).refine((s) => s.mode !== "Alternate" || splitTeams(s.teams).length < 2 || s.referenceDate !== "", {
  path: ["referenceDate"], message: "Informe um dia em que a primeira turma trabalhou.",
});
const configSchema = z.object({
  validFrom: z.string().min(1, "Informe a data."),
  shifts: z.array(shiftSchema).min(1, "Informe ao menos um turno.").max(6),
}).refine((c) => new Set(c.shifts.map((s) => s.code.trim().toUpperCase())).size === c.shifts.length, { path: ["shifts"], message: "Há turnos com o mesmo código." })
  .refine((c) => new Set(c.shifts.map((s) => s.start)).size === c.shifts.length, { path: ["shifts"], message: "Há turnos com o mesmo horário de início." });
type ConfigForm = z.infer<typeof configSchema>;

const toForm = (validFrom: string, shifts: ShiftDefinition[]): ConfigForm => ({
  validFrom,
  shifts: shifts.map((s) => ({
    code: s.code, name: s.name, start: s.start, teams: s.teams.join(", "), mode: s.mode, referenceDate: s.referenceDate ?? "", daysPerTeam: s.daysPerTeam || 1,
  })),
});

/** Proposta inicial: dois turnos de 12 horas, A e B de dia, C e D à noite, revezando dia sim, dia não. */
const defaults = (today: string): ConfigForm => toForm(today, [
  { code: "D", name: "Turno do dia", start: "06:00", teams: ["A", "B"], mode: "Alternate", referenceDate: today, daysPerTeam: 1 },
  { code: "N", name: "Turno da noite", start: "18:00", teams: ["C", "D"], mode: "Alternate", referenceDate: today, daysPerTeam: 1 },
]);

const FieldError = ({ message }: { message?: string }) => (message ? <p className="text-xs text-destructive">{message}</p> : null);

/** Versões da configuração: cada uma vale a partir da sua data até a seguinte. */
const ConfigCard = ({ versions }: { versions: ShiftConfigVersion[] }) => {
  const actions = useShiftActions();
  const today = useMemo(todayBR, []);
  const current = useMemo(() => [...versions].reverse().find((v) => v.validFrom <= today) ?? versions[versions.length - 1], [versions, today]);
  const [selected, setSelected] = useState<string>(current?.validFrom ?? NEW);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const version = versions.find((v) => v.validFrom === selected);

  /** Valores do formulário para a escolha: a versão escolhida, ou uma nova partindo da que está em vigor. */
  const valuesFor = () => (version ? toForm(version.validFrom, version.config.shifts) : current ? toForm(today, current.config.shifts) : defaults(today));
  const form = useForm<ConfigForm>({ resolver: zodResolver(configSchema), defaultValues: valuesFor() });
  const loaded = useRef(`${selected}|${version?.updatedAtUtc}`);
  const shifts = useFieldArray({ control: form.control, name: "shifts" });
  const errors = form.formState.errors;
  const watched = form.watch("shifts");

  // Recarrega o formulário só quando muda a versão escolhida ou ela é regravada, não a cada atualização da tela.
  useEffect(() => {
    const key = `${selected}|${version?.updatedAtUtc}`;
    if (loaded.current === key) return;
    loaded.current = key;
    form.reset(valuesFor());
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selected, version?.updatedAtUtc]);

  const submit = form.handleSubmit((v) => actions.saveVersion.mutate({
    validFrom: v.validFrom,
    shifts: v.shifts.map((s) => ({
      code: s.code.trim().toUpperCase(), name: s.name.trim(), start: s.start, teams: splitTeams(s.teams), mode: s.mode,
      referenceDate: s.mode === "Alternate" && s.referenceDate ? s.referenceDate : null, daysPerTeam: s.daysPerTeam,
    })),
  }, { onSuccess: () => setSelected(v.validFrom) }));

  return (
    <Card className="mb-6">
      <CardHeader>
        <CardTitle className="text-base">Turnos e turmas</CardTitle>
        <CardDescription>
          Cada turno vai do seu início até o início do próximo, no horário de Brasília. A permanência pertence ao turno e à turma do momento da
          entrada do caminhão. Uma configuração vale a partir da data informada; o que aconteceu antes continua classificado pela anterior.
        </CardDescription>
      </CardHeader>
      <CardContent>
        <form className="space-y-5" onSubmit={submit} noValidate>
          <div className="grid gap-4 md:grid-cols-4">
            <div className="space-y-1.5">
              <Label htmlFor="shift-version">Configuração</Label>
              <Select value={selected} onValueChange={setSelected}>
                <SelectTrigger id="shift-version"><SelectValue /></SelectTrigger>
                <SelectContent>
                  {versions.map((v) => (
                    <SelectItem key={v.validFrom} value={v.validFrom}>
                      A partir de {formatDay(v.validFrom)}{v.validFrom === current?.validFrom ? " (em vigor)" : ""}
                    </SelectItem>
                  ))}
                  <SelectItem value={NEW}>Nova configuração…</SelectItem>
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="shift-valid-from">Vale a partir de</Label>
              <Input id="shift-valid-from" type="date" {...form.register("validFrom")} />
              <FieldError message={errors.validFrom?.message} />
            </div>
          </div>

          {shifts.fields.map((field, i) => {
            const mode = watched?.[i]?.mode ?? "Alternate";
            const first = splitTeams(watched?.[i]?.teams ?? "")[0] ?? "primeira";
            const e = errors.shifts?.[i];
            return (
              <div key={field.id} className="rounded-lg border p-4">
                <div className="grid gap-4 md:grid-cols-6">
                  <div className="space-y-1.5">
                    <Label htmlFor={`shift-${i}-code`}>Código</Label>
                    <Input id={`shift-${i}-code`} {...form.register(`shifts.${i}.code`)} />
                    <FieldError message={e?.code?.message} />
                  </div>
                  <div className="space-y-1.5 md:col-span-2">
                    <Label htmlFor={`shift-${i}-name`}>Nome do turno</Label>
                    <Input id={`shift-${i}-name`} {...form.register(`shifts.${i}.name`)} />
                    <FieldError message={e?.name?.message} />
                  </div>
                  <div className="space-y-1.5">
                    <Label htmlFor={`shift-${i}-start`}>Início</Label>
                    <Input id={`shift-${i}-start`} type="time" {...form.register(`shifts.${i}.start`)} />
                    <FieldError message={e?.start?.message} />
                  </div>
                  <div className="space-y-1.5 md:col-span-2">
                    <Label htmlFor={`shift-${i}-teams`}>Turmas</Label>
                    <Input id={`shift-${i}-teams`} placeholder="A, B" {...form.register(`shifts.${i}.teams`)} />
                    <FieldError message={e?.teams?.message} />
                    {!e?.teams && <p className="text-xs text-muted-foreground">Separadas por vírgula, na ordem do revezamento.</p>}
                  </div>
                  <div className="space-y-1.5 md:col-span-2">
                    <Label htmlFor={`shift-${i}-mode`}>Turma de cada dia</Label>
                    <Controller control={form.control} name={`shifts.${i}.mode`} render={({ field: f }) => (
                      <Select value={f.value} onValueChange={f.onChange}>
                        <SelectTrigger id={`shift-${i}-mode`}><SelectValue /></SelectTrigger>
                        <SelectContent>{MODES.map((m) => <SelectItem key={m.value} value={m.value}>{m.label}</SelectItem>)}</SelectContent>
                      </Select>
                    )} />
                    <p className="text-xs text-muted-foreground">{MODES.find((m) => m.value === mode)?.hint}</p>
                  </div>
                  {mode === "Alternate" && (
                    <>
                      <div className="space-y-1.5 md:col-span-2">
                        <Label htmlFor={`shift-${i}-reference`}>Data de referência</Label>
                        <Input id={`shift-${i}-reference`} type="date" {...form.register(`shifts.${i}.referenceDate`)} />
                        <FieldError message={e?.referenceDate?.message} />
                        {!e?.referenceDate && <p className="text-xs text-muted-foreground">Um dia em que a turma {first} trabalhou neste turno.</p>}
                      </div>
                      <div className="space-y-1.5">
                        <Label htmlFor={`shift-${i}-days`}>Dias seguidos</Label>
                        <Input id={`shift-${i}-days`} type="number" min={1} max={31} {...form.register(`shifts.${i}.daysPerTeam`)} />
                        <FieldError message={e?.daysPerTeam?.message} />
                      </div>
                    </>
                  )}
                  <div className="flex items-start justify-end pt-6 md:col-start-6">
                    <Button type="button" variant="ghost" size="sm" disabled={shifts.fields.length <= 1} onClick={() => shifts.remove(i)}>
                      <Trash2 className="mr-1 h-4 w-4" /> Remover turno
                    </Button>
                  </div>
                </div>
              </div>
            );
          })}
          <FieldError message={errors.shifts?.root?.message ?? (errors.shifts as { message?: string } | undefined)?.message} />

          <div className="flex flex-wrap gap-2">
            <Button type="button" variant="outline" disabled={shifts.fields.length >= 6}
              onClick={() => shifts.append({ code: "", name: "", start: "00:00", teams: "", mode: "Alternate", referenceDate: today, daysPerTeam: 1 })}>
              <Plus className="mr-1 h-4 w-4" /> Adicionar turno
            </Button>
            <Button type="submit" disabled={actions.saveVersion.isPending}>
              {actions.saveVersion.isPending && <Loader2 className="mr-2 h-4 w-4 animate-spin" />} Gravar no Supabase
            </Button>
            {version && (
              <Button type="button" variant="ghost" className="text-destructive" onClick={() => setConfirmDelete(true)}>
                Excluir esta configuração
              </Button>
            )}
          </div>
        </form>
      </CardContent>

      <Dialog open={confirmDelete} onOpenChange={setConfirmDelete}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Excluir a configuração de {version ? formatDay(version.validFrom) : ""}?</DialogTitle>
            <DialogDescription>
              A partir dessa data volta a valer a configuração anterior. Se não houver anterior, as permanências do período ficam sem turno e sem turma.
            </DialogDescription>
          </DialogHeader>
          <DialogFooter>
            <Button variant="outline" onClick={() => setConfirmDelete(false)}>Cancelar</Button>
            <Button variant="destructive" disabled={actions.deleteVersion.isPending}
              onClick={() => version && actions.deleteVersion.mutate(version.validFrom, { onSuccess: () => { setConfirmDelete(false); setSelected(NEW); } })}>
              Excluir
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </Card>
  );
};

/** Escala dos próximos dias, com o ajuste de trocas e folgas. */
const ScheduleCard = ({ view }: { view: ShiftConfigView }) => {
  const actions = useShiftActions();
  const [editing, setEditing] = useState<ShiftAssignment | null>(null);
  const [teams, setTeams] = useState<string[]>([]);
  const [note, setNote] = useState("");
  const options = useMemo(() => {
    if (!editing) return [];
    const version = [...view.versions].reverse().find((v) => v.validFrom <= editing.shiftDate);
    return version?.config.shifts.find((s) => s.code === editing.shiftCode)?.teams ?? [];
  }, [editing, view.versions]);

  const open = (a: ShiftAssignment) => {
    setEditing(a);
    setTeams(a.teams);
    setNote(view.overrides.find((o) => o.shiftDate === a.shiftDate && o.shiftCode === a.shiftCode)?.note ?? "");
  };
  const close = () => setEditing(null);
  const busy = actions.saveOverride.isPending || actions.deleteOverride.isPending;

  return (
    <Card className="mb-6">
      <CardHeader>
        <CardTitle className="text-base">Escala dos próximos 14 dias</CardTitle>
        <CardDescription>
          É assim que as permanências serão classificadas. Em caso de troca ou folga, ajuste a turma do dia; o ajuste vale sobre o revezamento.
        </CardDescription>
      </CardHeader>
      <CardContent>
        {view.preview.length === 0 ? (
          <p className="py-4 text-sm text-muted-foreground">Sem configuração em vigor. Grave uma configuração acima.</p>
        ) : (
          <Table>
            <TableHeader>
              <TableRow><TableHead>Data</TableHead><TableHead>Turno</TableHead><TableHead>Horário</TableHead><TableHead>Turma</TableHead><TableHead /></TableRow>
            </TableHeader>
            <TableBody>
              {view.preview.map((a) => (
                <TableRow key={`${a.shiftDate}-${a.shiftCode}`}>
                  <TableCell className="whitespace-nowrap tabular-nums">{formatDay(a.shiftDate)} <span className="text-muted-foreground">{weekday(a.shiftDate)}</span></TableCell>
                  <TableCell>{a.shiftName}</TableCell>
                  <TableCell className="tabular-nums">{a.start} às {a.end}</TableCell>
                  <TableCell>
                    {a.teams.length > 0 ? a.teams.join(" e ") : <span className="text-amber-700">não informada</span>}
                    {a.overridden && <Badge variant="secondary" className="ml-2">ajustado</Badge>}
                  </TableCell>
                  <TableCell className="text-right">
                    <Button variant="ghost" size="sm" onClick={() => open(a)} aria-label={`Ajustar ${a.shiftName} de ${formatDay(a.shiftDate)}`}>
                      <Pencil className="mr-1 h-4 w-4" /> Ajustar
                    </Button>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </CardContent>

      <Dialog open={editing !== null} onOpenChange={(o) => { if (!o) close(); }}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{editing ? `${editing.shiftName} de ${formatDay(editing.shiftDate)}` : ""}</DialogTitle>
            <DialogDescription>Marque a turma que trabalhou neste turno. Vale só para este dia.</DialogDescription>
          </DialogHeader>
          <div className="space-y-3">
            {options.map((t) => (
              <div key={t} className="flex items-center gap-2">
                <Checkbox id={`team-${t}`} checked={teams.includes(t)}
                  onCheckedChange={(v) => setTeams((cur) => (v === true ? [...cur.filter((x) => x !== t), t] : cur.filter((x) => x !== t)))} />
                <Label htmlFor={`team-${t}`}>Turma {t}</Label>
              </div>
            ))}
            <div className="space-y-1.5">
              <Label htmlFor="override-note">Observação</Label>
              <Input id="override-note" maxLength={200} value={note} onChange={(e) => setNote(e.target.value)} placeholder="Opcional: troca, folga…" />
            </div>
          </div>
          <DialogFooter>
            {editing?.overridden && (
              <Button variant="ghost" disabled={busy}
                onClick={() => editing && actions.deleteOverride.mutate({ shiftDate: editing.shiftDate, shiftCode: editing.shiftCode }, { onSuccess: close })}>
                Voltar à escala
              </Button>
            )}
            <Button variant="outline" onClick={close}>Cancelar</Button>
            <Button disabled={busy || teams.length === 0}
              onClick={() => editing && actions.saveOverride.mutate(
                { shiftDate: editing.shiftDate, shiftCode: editing.shiftCode, teams: options.filter((t) => teams.includes(t)), note: note.trim() || undefined },
                { onSuccess: close })}>
              Gravar ajuste
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </Card>
  );
};

const describeLog = (detail: string): string => {
  try {
    const d = JSON.parse(detail) as { validFrom?: string; shiftDate?: string; shiftCode?: string; teams?: string[]; note?: string };
    if (d.shiftDate) return `${formatDay(d.shiftDate)}, turno ${d.shiftCode}${d.teams ? `: ${d.teams.join(" e ")}` : ""}${d.note ? ` (${d.note})` : ""}`;
    if (d.validFrom) return `válida a partir de ${formatDay(d.validFrom)}`;
  } catch { /* detalhe em formato inesperado: mostra como veio */ }
  return detail;
};

const Shifts = () => {
  const shifts = useShifts();

  return (
    <>
      <PageHeader title="Turnos e turmas"
        description="Define os turnos, as turmas responsáveis por cada um e a escala. A configuração fica guardada no Supabase e é usada nas pesquisas e nos indicadores do painel; a coleta nas docas não depende dela." />

      {shifts.isLoading && <Loading text="Lendo a configuração no Supabase…" />}
      {shifts.error && <ErrorAlert error={shifts.error} />}
      {shifts.data && !shifts.data.available && (
        <Alert>
          <CloudOff className="h-4 w-4" />
          <AlertTitle>Configuração indisponível</AlertTitle>
          <AlertDescription>{shifts.data.reason}</AlertDescription>
        </Alert>
      )}
      {shifts.data?.available && (
        <>
          <ConfigCard versions={shifts.data.versions} />
          <ScheduleCard view={shifts.data} />
          <Card>
            <CardHeader>
              <CardTitle className="text-base">Histórico de alterações</CardTitle>
              <CardDescription>Últimas 30 alterações gravadas por este coletor.</CardDescription>
            </CardHeader>
            <CardContent>
              {shifts.data.log.length === 0 ? (
                <p className="py-4 text-sm text-muted-foreground">Nenhuma alteração registrada.</p>
              ) : (
                <Table>
                  <TableHeader><TableRow><TableHead>Quando</TableHead><TableHead>Alteração</TableHead><TableHead>Detalhe</TableHead></TableRow></TableHeader>
                  <TableBody>
                    {shifts.data.log.map((l, i) => (
                      <TableRow key={`${l.changedAtUtc}-${i}`}>
                        <TableCell className="whitespace-nowrap tabular-nums">{formatUtcBR(l.changedAtUtc)}</TableCell>
                        <TableCell>{ACTIONS[l.action] ?? l.action}</TableCell>
                        <TableCell>{describeLog(l.detail)}</TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              )}
            </CardContent>
          </Card>
        </>
      )}
    </>
  );
};

export default Shifts;
