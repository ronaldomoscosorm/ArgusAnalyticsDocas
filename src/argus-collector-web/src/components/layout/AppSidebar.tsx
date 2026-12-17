import { Link, NavLink } from "react-router-dom";
import { branding } from "@/lib/branding";
import { cn } from "@/lib/utils";
import { navigation } from "./navigation";

/** Marca no topo do menu: ícone e nome do produto. */
export const SidebarBrand = ({ onNavigate }: { onNavigate?: () => void }) => (
  <Link to="/" onClick={onNavigate}
    className="flex items-center gap-3 rounded-md px-2 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring">
    <img src={branding.clientLogo} alt="" className="h-10 w-10 shrink-0 object-contain" />
    <span className="text-base font-bold tracking-tight text-white">{branding.clientName}</span>
  </Link>
);

/** Itens do menu agrupados; o ativo fica com fundo claro e barra laranja à esquerda. */
export const SidebarNav = ({ onNavigate }: { onNavigate?: () => void }) => (
  <nav aria-label="Menu principal" className="flex flex-col gap-5">
    {navigation.map((group) => (
      <div key={group.title}>
        <p className="mb-1 px-3 text-[11px] font-semibold uppercase tracking-wider text-white/50">{group.title}</p>
        <ul className="flex flex-col gap-0.5">
          {group.items.map(({ to, label, icon: Icon, end }) => (
            <li key={to}>
              <NavLink to={to} end={end} onClick={onNavigate}
                className={({ isActive }) => cn(
                  "flex items-center gap-3 rounded-md border-l-[3px] px-3 py-2 text-sm font-medium transition-colors",
                  "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
                  isActive ? "border-brand bg-white/10 text-white" : "border-transparent text-white/75 hover:bg-white/10 hover:text-white",
                )}>
                <Icon className="h-4 w-4 shrink-0" aria-hidden="true" />
                {label}
              </NavLink>
            </li>
          ))}
        </ul>
      </div>
    ))}
  </nav>
);

/** Menu lateral fixo, visível a partir de telas largas (lg). */
export const AppSidebar = () => (
  <aside className="sticky top-0 hidden h-screen w-64 shrink-0 flex-col border-t-4 border-brand bg-primary text-primary-foreground lg:flex">
    <div className="flex h-16 items-center px-3">
      <SidebarBrand />
    </div>
    <div className="flex-1 overflow-y-auto px-3 pb-6 pt-2">
      <SidebarNav />
    </div>
  </aside>
);
