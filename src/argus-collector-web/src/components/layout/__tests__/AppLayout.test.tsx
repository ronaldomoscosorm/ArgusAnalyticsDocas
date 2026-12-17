import { describe, expect, it } from "vitest";
import { fireEvent, render, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { AppLayout } from "@/components/layout/AppLayout";

const renderAt = (path: string) => render(<MemoryRouter initialEntries={[path]}><AppLayout><p>conteúdo</p></AppLayout></MemoryRouter>);

describe("Menu lateral", () => {
  it("mostra todas as telas agrupadas e marca a atual", () => {
    renderAt("/placas");
    const nav = screen.getByRole("navigation", { name: "Menu principal" });
    expect(within(nav).getAllByRole("link")).toHaveLength(15);
    expect(within(nav).getByRole("link", { name: "Placas" })).toHaveAttribute("aria-current", "page");
    expect(within(nav).getByRole("link", { name: "Acompanhamento" })).not.toHaveAttribute("aria-current");
    expect(within(nav).getByText("Docas", { selector: "p" })).toBeInTheDocument();
    expect(screen.getByText(/Powered by/)).toBeInTheDocument();
  });

  it("abre e fecha o menu em telas estreitas", async () => {
    renderAt("/");
    fireEvent.click(screen.getByRole("button", { name: "Abrir menu" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("link", { name: "Placas" }));
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });
});
