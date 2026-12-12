import { Badge } from "@/components/ui/badge";
import { cn } from "@/lib/utils";
import type { CaptureHealth, SessionState, TestStepStatus } from "@/lib/types";

const tone = {
  ok: "border-emerald-200 bg-emerald-50 text-emerald-800",
  warn: "border-amber-200 bg-amber-50 text-amber-900",
  bad: "border-red-200 bg-red-50 text-red-800",
  info: "border-sky-200 bg-sky-50 text-sky-800",
  neutral: "border-slate-200 bg-slate-50 text-slate-700",
};

const Pill = ({ className, children }: { className: string; children: React.ReactNode }) => (
  <Badge variant="outline" className={cn("whitespace-nowrap font-medium", className)}>{children}</Badge>
);

const stateLabel: Record<SessionState, [string, string]> = {
  Scheduled: ["Agendada", tone.neutral],
  Running: ["Em andamento", tone.info],
  Completed: ["Concluída", tone.ok],
  Stopped: ["Encerrada", tone.neutral],
  Interrupted: ["Interrompida", tone.warn],
  Failed: ["Falhou", tone.bad],
};

export const SessionStateBadge = ({ state }: { state: SessionState }) => {
  const [label, cls] = stateLabel[state] ?? [state, tone.neutral];
  return <Pill className={cls}>{label}</Pill>;
};

const healthLabel: Record<CaptureHealth, [string, string]> = {
  Healthy: ["Sem perdas", tone.ok],
  Degraded: ["Possível perda", tone.warn],
  Failed: ["Falha de gravação", tone.bad],
};

export const HealthBadge = ({ health }: { health: CaptureHealth }) => {
  const [label, cls] = healthLabel[health] ?? [health, tone.neutral];
  return <Pill className={cls}>{label}</Pill>;
};

export const StepBadge = ({ status }: { status: TestStepStatus }) =>
  status === "Ok" ? <Pill className={tone.ok}>OK</Pill>
    : status === "Failed" ? <Pill className={tone.bad}>Falhou</Pill>
    : status === "Ignored" ? <Pill className={tone.warn}>Ignorado</Pill>
    : <Pill className={tone.neutral}>Não testado</Pill>;

export const ConnectionBadge = ({ connected, running }: { connected: boolean; running: boolean }) =>
  !running ? <Pill className={tone.neutral}>Sem captura</Pill>
    : connected ? <Pill className={tone.ok}>Conectada</Pill>
    : <Pill className={tone.warn}>Desconectada</Pill>;
