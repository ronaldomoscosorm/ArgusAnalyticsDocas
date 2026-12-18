import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import Shifts from "@/pages/Shifts";
import { collectorApi } from "@/lib/collectorApi";
import type { ShiftConfigView } from "@/lib/types";

vi.mock("@/lib/collectorApi", () => ({
  collectorApi: { shifts: vi.fn(), saveShiftVersion: vi.fn(), deleteShiftVersion: vi.fn(), saveShiftOverride: vi.fn(), deleteShiftOverride: vi.fn() },
}));
vi.mock("sonner", () => ({ toast: { success: vi.fn(), error: vi.fn() } }));
const api = vi.mocked(collectorApi);
const wrapper = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
);

const view: ShiftConfigView = {
  available: true, reason: null,
  versions: [{
    validFrom: "2026-12-01", updatedAtUtc: "2026-12-18T12:00:00Z",
    config: {
      shifts: [
        { code: "D", name: "Turno do dia", start: "06:00", teams: ["A", "B"], mode: "Alternate", referenceDate: "2026-12-17", daysPerTeam: 1 },
        { code: "N", name: "Turno da noite", start: "18:00", teams: ["C", "D"], mode: "Together", referenceDate: null, daysPerTeam: 1 },
      ],
    },
  }],
  overrides: [{ shiftDate: "2026-12-19", shiftCode: "D", teams: ["B"], note: "troca", updatedAtUtc: "2026-12-18T12:05:00Z" }],
  log: [{ changedAtUtc: "2026-12-18T12:05:00Z", action: "override-saved", detail: '{"shiftDate":"2026-12-19","shiftCode":"D","teams":["B"],"note":"troca"}' }],
  preview: [
    { shiftDate: "2026-12-18", shiftCode: "D", shiftName: "Turno do dia", start: "06:00", end: "18:00", teams: ["B"], overridden: false },
    { shiftDate: "2026-12-18", shiftCode: "N", shiftName: "Turno da noite", start: "18:00", end: "06:00", teams: ["C", "D"], overridden: false },
    { shiftDate: "2026-12-19", shiftCode: "D", shiftName: "Turno do dia", start: "06:00", end: "18:00", teams: ["B"], overridden: true },
  ],
};

beforeEach(() => {
  vi.clearAllMocks();
  api.shifts.mockResolvedValue(view);
  api.saveShiftVersion.mockResolvedValue(view.versions[0]);
  api.saveShiftOverride.mockResolvedValue(view.overrides[0]);
});

describe("Turnos e turmas", () => {
  it("mostra a configuração em vigor, a escala e o histórico", async () => {
    render(<Shifts />, { wrapper });
    expect(await screen.findByDisplayValue("Turno do dia")).toBeInTheDocument();
    expect(screen.getByDisplayValue("A, B")).toBeInTheDocument();
    expect(screen.getByDisplayValue("2026-12-17")).toBeInTheDocument();
    expect(screen.getByText("C e D")).toBeInTheDocument();
    expect(screen.getByText("ajustado")).toBeInTheDocument();
    expect(screen.getByText("19/12/2026, turno D: B (troca)")).toBeInTheDocument();
    expect(screen.getByText("Ajuste de um dia gravado")).toBeInTheDocument();
  });

  it("grava a configuração com as turmas separadas e o código em maiúsculas", async () => {
    render(<Shifts />, { wrapper });
    const teams = await screen.findByDisplayValue("A, B");
    fireEvent.change(teams, { target: { value: "a1 , b1," } });
    fireEvent.click(screen.getByRole("button", { name: /Gravar no Supabase/ }));
    await waitFor(() => expect(api.saveShiftVersion).toHaveBeenCalled());
    expect(api.saveShiftVersion.mock.calls[0][0]).toEqual({
      validFrom: "2026-12-01",
      shifts: [
        { code: "D", name: "Turno do dia", start: "06:00", teams: ["a1", "b1"], mode: "Alternate", referenceDate: "2026-12-17", daysPerTeam: 1 },
        { code: "N", name: "Turno da noite", start: "18:00", teams: ["C", "D"], mode: "Together", referenceDate: null, daysPerTeam: 1 },
      ],
    });
  });

  it("não grava turno sem turma", async () => {
    render(<Shifts />, { wrapper });
    fireEvent.change(await screen.findByDisplayValue("A, B"), { target: { value: " " } });
    fireEvent.click(screen.getByRole("button", { name: /Gravar no Supabase/ }));
    expect(await screen.findByText("Informe ao menos uma turma.")).toBeInTheDocument();
    expect(api.saveShiftVersion).not.toHaveBeenCalled();
  });

  it("ajusta a turma de um dia", async () => {
    render(<Shifts />, { wrapper });
    fireEvent.click(await screen.findByRole("button", { name: "Ajustar Turno do dia de 18/12/2026" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByLabelText("Turma B"));
    fireEvent.click(within(dialog).getByLabelText("Turma A"));
    fireEvent.change(within(dialog).getByLabelText("Observação"), { target: { value: "folga" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Gravar ajuste" }));
    await waitFor(() => expect(api.saveShiftOverride).toHaveBeenCalled());
    expect(api.saveShiftOverride.mock.calls[0][0]).toEqual({ shiftDate: "2026-12-18", shiftCode: "D", teams: ["A"], note: "folga" });
  });

  it("avisa quando a configuração não pode ser lida do Supabase", async () => {
    api.shifts.mockResolvedValue({ available: false, reason: "Configure a conexão com o Supabase.", versions: [], overrides: [], log: [], preview: [] });
    render(<Shifts />, { wrapper });
    expect(await screen.findByText("Configure a conexão com o Supabase.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Gravar no Supabase/ })).not.toBeInTheDocument();
  });
});
