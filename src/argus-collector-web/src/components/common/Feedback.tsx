import { AlertCircle, Loader2 } from "lucide-react";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";

export const ErrorAlert = ({ error, title = "Não foi possível carregar" }: { error: unknown; title?: string }) => (
  <Alert variant="destructive">
    <AlertCircle className="h-4 w-4" />
    <AlertTitle>{title}</AlertTitle>
    <AlertDescription>{error instanceof Error ? error.message : String(error)}</AlertDescription>
  </Alert>
);

export const Loading = ({ text = "Carregando…" }: { text?: string }) => (
  <div className="flex items-center gap-2 py-6 text-sm text-muted-foreground">
    <Loader2 className="h-4 w-4 animate-spin" /> {text}
  </div>
);

export const PageHeader = ({ title, description, actions }: { title: string; description?: string; actions?: React.ReactNode }) => (
  <div className="mb-6 flex flex-wrap items-end justify-between gap-4">
    <div>
      <h1 className="text-2xl font-bold tracking-tight">{title}</h1>
      {description && <p className="mt-1 text-sm text-muted-foreground">{description}</p>}
    </div>
    {actions && <div className="flex gap-2">{actions}</div>}
  </div>
);

export const Stat = ({ label, value, hint, emphasis }: { label: string; value: React.ReactNode; hint?: React.ReactNode; emphasis?: "warn" | "bad" }) => (
  <div className="rounded-lg border bg-card p-4">
    <div className="text-xs font-medium uppercase tracking-wide text-muted-foreground">{label}</div>
    <div className={`mt-1 text-2xl font-semibold tabular-nums ${emphasis === "bad" ? "text-red-700" : emphasis === "warn" ? "text-amber-700" : ""}`}>{value}</div>
    {hint && <div className="mt-1 text-xs text-muted-foreground">{hint}</div>}
  </div>
);
