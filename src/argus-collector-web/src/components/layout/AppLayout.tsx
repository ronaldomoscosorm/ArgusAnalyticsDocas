import { ReactNode } from "react";
import { AppSidebar } from "./AppSidebar";
import { AppHeader } from "./AppHeader";
import { AppFooter } from "./AppFooter";

type Props = {
  children: ReactNode;
};

/**
 * Layout raiz: menu lateral fixo (telas largas) ou barra com botão de menu (telas estreitas), conteúdo e footer.
 * Garante que o footer "Powered by R&M Tecnologia" fique visível mesmo em telas com pouco conteúdo.
 */
export const AppLayout = ({ children }: Props) => {
  return (
    <div className="flex min-h-screen bg-background">
      <AppSidebar />
      <div className="flex min-w-0 flex-1 flex-col">
        <AppHeader />
        <main className="container flex-1 py-6">{children}</main>
        <AppFooter />
      </div>
    </div>
  );
};
