/** Exibição em America/Sao_Paulo; a API armazena e devolve UTC. */
const TIME_ZONE = "America/Sao_Paulo";

const dateTime = new Intl.DateTimeFormat("pt-BR", {
  timeZone: TIME_ZONE,
  day: "2-digit", month: "2-digit", year: "numeric",
  hour: "2-digit", minute: "2-digit", second: "2-digit",
});

/** `dd/MM/yyyy HH:mm:ss` no horário de Brasília; "—" quando vazio. */
export const formatUtcBR = (iso: string | null | undefined): string =>
  iso ? dateTime.format(new Date(iso)).replace(", ", " ") : "—";

/** Duração legível: 1d 02:03:04 ou 02:03:04. */
export const formatDuration = (totalSeconds: number | null | undefined): string => {
  if (totalSeconds === null || totalSeconds === undefined) return "—";
  const s = Math.max(0, Math.floor(totalSeconds));
  const d = Math.floor(s / 86400);
  const hms = [Math.floor((s % 86400) / 3600), Math.floor((s % 3600) / 60), s % 60]
    .map((n) => String(n).padStart(2, "0")).join(":");
  return d > 0 ? `${d}d ${hms}` : hms;
};

/** Tempo decorrido desde um instante, para "há quanto tempo". */
export const secondsSince = (iso: string | null | undefined, nowMs = Date.now()): number | null =>
  iso ? (nowMs - new Date(iso).getTime()) / 1000 : null;

export const formatBytes = (bytes: number | null | undefined): string => {
  if (bytes === null || bytes === undefined) return "—";
  const units = ["B", "KB", "MB", "GB", "TB"];
  let v = bytes;
  let i = 0;
  while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
  return `${v.toLocaleString("pt-BR", { maximumFractionDigits: i === 0 ? 0 : 1 })} ${units[i]}`;
};

export const formatNumber = (n: number | null | undefined): string => (n ?? 0).toLocaleString("pt-BR");

/** Valor para `<input type="datetime-local">` no horário do navegador (yyyy-MM-ddTHH:mm). */
export const toLocalInput = (d: Date): string => {
  const p = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
};

/** `toLocalInput` de algumas horas atrás (filtros "últimas 24 h"). */
export const localInputHoursAgo = (hours: number, nowMs = Date.now()): string => toLocalInput(new Date(nowMs - hours * 3600 * 1000));
