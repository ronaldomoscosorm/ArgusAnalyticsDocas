import "@testing-library/jest-dom/vitest";
import { cleanup } from "@testing-library/react";
import { afterEach } from "vitest";

// Limpa o DOM entre testes para isolar cada caso.
afterEach(() => {
  cleanup();
});

// jsdom não implementa ResizeObserver, usado pelos componentes Radix (Checkbox, Select).
if (!("ResizeObserver" in globalThis)) {
  globalThis.ResizeObserver = class {
    observe() {}
    unobserve() {}
    disconnect() {}
  } as unknown as typeof ResizeObserver;
}
