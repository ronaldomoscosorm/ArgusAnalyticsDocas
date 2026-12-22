import type { LucideIcon } from "lucide-react";
import {
  Activity, BarChart3, Bell, Camera, Car, Image, ClipboardCheck, Clock, Database, FileUp, Layers, Lightbulb, ListTree, PlayCircle, Stethoscope, Users, Video, Warehouse,
} from "lucide-react";

export type NavItem = { to: string; label: string; icon: LucideIcon; end?: boolean };
export type NavGroup = { title: string; items: NavItem[] };

/** Menu lateral, agrupado por assunto. Nova tela: acrescente aqui e a rota em App.tsx. */
export const navigation: NavGroup[] = [
  {
    title: "Coleta",
    items: [
      { to: "/", label: "Acompanhamento", icon: Activity, end: true },
      { to: "/coleta/nova", label: "Nova coleta", icon: PlayCircle },
      { to: "/cameras", label: "Câmeras", icon: Camera },
      { to: "/eventos", label: "Eventos", icon: ListTree },
      { to: "/importacao", label: "Importação", icon: FileUp },
    ],
  },
  {
    title: "Docas",
    items: [
      { to: "/docas", label: "Docas", icon: Warehouse },
      { to: "/permanencias", label: "Permanências", icon: Clock },
      { to: "/placas", label: "Placas", icon: Car },
      { to: "/qualidade", label: "Qualidade", icon: ClipboardCheck },
      { to: "/turnos", label: "Turnos e turmas", icon: Users },
      { to: "/sinalizadores", label: "Sinalizadores", icon: Lightbulb },
      { to: "/gravacao", label: "Gravação", icon: Video },
      { to: "/fotos", label: "Fotos", icon: Image },
      { to: "/notificacoes", label: "Notificações", icon: Bell },
    ],
  },
  {
    title: "Análise e vídeo",
    items: [
      { to: "/analiticos", label: "Analíticos", icon: BarChart3 },
      { to: "/overlay", label: "Overlay", icon: Layers },
    ],
  },
  {
    title: "Sistema",
    items: [
      { to: "/supabase", label: "Supabase", icon: Database },
      { to: "/diagnostico", label: "Diagnóstico", icon: Stethoscope },
    ],
  },
];
