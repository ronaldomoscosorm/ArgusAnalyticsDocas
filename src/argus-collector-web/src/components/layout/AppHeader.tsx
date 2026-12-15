import { Link, NavLink } from "react-router-dom";
import { branding } from "@/lib/branding";
import { cn } from "@/lib/utils";

const links = [
  { to: "/", label: "Acompanhamento", end: true },
  { to: "/coleta/nova", label: "Nova coleta" },
  { to: "/cameras", label: "Câmeras" },
  { to: "/eventos", label: "Eventos" },
  { to: "/analiticos", label: "Analíticos" },
  { to: "/docas", label: "Docas" },
  { to: "/permanencias", label: "Permanências" },
  { to: "/notificacoes", label: "Notificações" },
  { to: "/overlay", label: "Overlay" },
  { to: "/sinalizadores", label: "Sinalizadores" },
  { to: "/supabase", label: "Supabase" },
  { to: "/importacao", label: "Importação" },
  { to: "/diagnostico", label: "Diagnóstico" },
];

/** Header com logo do cliente e navegação principal. */
export const AppHeader = () => (
  <header className="sticky top-0 z-40 border-b border-border bg-background text-foreground">
    <div className="container flex h-16 items-center justify-between gap-6">
      <Link to="/" className="flex shrink-0 items-center gap-3">
        <img src={branding.clientLogo} alt={branding.clientName} className="h-9 w-9 object-contain" />
        <span className="text-base font-bold tracking-tight text-foreground">{branding.clientName}</span>
      </Link>
      <nav className="flex items-center gap-1 overflow-x-auto">
        {links.map((l) => (
          <NavLink
            key={l.to}
            to={l.to}
            end={l.end}
            className={({ isActive }) =>
              cn("whitespace-nowrap rounded-md px-3 py-2 text-sm font-medium transition-colors",
                isActive ? "bg-primary text-primary-foreground" : "text-muted-foreground hover:bg-muted hover:text-foreground")}
          >
            {l.label}
          </NavLink>
        ))}
      </nav>
    </div>
  </header>
);
