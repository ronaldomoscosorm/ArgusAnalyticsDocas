import { useState } from "react";
import * as DialogPrimitive from "@radix-ui/react-dialog";
import { Menu, X } from "lucide-react";
import { SidebarBrand, SidebarNav } from "./AppSidebar";

/** Barra superior em telas estreitas: marca e botão que abre o menu lateral sobre a página. */
export const AppHeader = () => {
  const [open, setOpen] = useState(false);
  const close = () => setOpen(false);

  return (
    <header className="sticky top-0 z-40 border-t-4 border-brand bg-primary text-primary-foreground shadow-sm lg:hidden">
      <div className="flex h-14 items-center justify-between px-4">
        <SidebarBrand />
        <DialogPrimitive.Root open={open} onOpenChange={setOpen}>
          <DialogPrimitive.Trigger aria-label="Abrir menu"
            className="rounded-md p-2 text-white hover:bg-white/10 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring">
            <Menu className="h-5 w-5" />
          </DialogPrimitive.Trigger>
          <DialogPrimitive.Portal>
            <DialogPrimitive.Overlay className="fixed inset-0 z-50 bg-black/60 data-[state=open]:animate-in data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=open]:fade-in-0" />
            <DialogPrimitive.Content
              className="fixed inset-y-0 left-0 z-50 flex w-72 max-w-[85vw] flex-col border-t-4 border-brand bg-primary text-primary-foreground shadow-xl data-[state=open]:animate-in data-[state=closed]:animate-out data-[state=closed]:slide-out-to-left data-[state=open]:slide-in-from-left">
              <DialogPrimitive.Title className="sr-only">Menu</DialogPrimitive.Title>
              <DialogPrimitive.Description className="sr-only">Navegação entre as telas do coletor</DialogPrimitive.Description>
              <div className="flex h-14 items-center justify-between px-3">
                <SidebarBrand onNavigate={close} />
                <DialogPrimitive.Close aria-label="Fechar menu"
                  className="rounded-md p-2 text-white hover:bg-white/10 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring">
                  <X className="h-5 w-5" />
                </DialogPrimitive.Close>
              </div>
              <div className="flex-1 overflow-y-auto px-3 pb-6 pt-2">
                <SidebarNav onNavigate={close} />
              </div>
            </DialogPrimitive.Content>
          </DialogPrimitive.Portal>
        </DialogPrimitive.Root>
      </div>
    </header>
  );
};
