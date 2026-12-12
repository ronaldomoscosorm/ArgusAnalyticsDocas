import { ReactNode } from "react";
import { AppHeader } from "./AppHeader";
import { AppFooter } from "./AppFooter";

type Props = {
  children: ReactNode;
};

/**
 * Layout raiz: header sticky + main flexível + footer fixo no fim.
 * Garante que o footer "Powered by R&M Tecnologia" fique visível mesmo
 * em telas com pouco conteúdo.
 */
export const AppLayout = ({ children }: Props) => {
  return (
    <div className="flex min-h-screen flex-col bg-background">
      <AppHeader />
      <main className="container flex-1 py-6">{children}</main>
      <AppFooter />
    </div>
  );
};
