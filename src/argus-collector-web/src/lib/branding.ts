/**
 * Configuração de marca (branding) de Coletor de Metadados AXIS.
 *
 * Toda customização visual passa por aqui. Os valores vêm do `.env.local`
 * para que o mesmo build sirva múltiplos clientes só trocando o env file
 * — não é necessário recompilar quando a marca muda.
 */

import clientLogo from "@/assets/client-logo.svg";
import rmtechoLogo from "@/assets/rmtecho-logo.png";

export type Branding = {
  /** Nome do cliente exibido no header e <title>. */
  clientName: string;
  /** Cor primária em hex (para uso fora do Tailwind, ex: charts). */
  primaryHex: string;
  /** Caminho do logo do cliente (carregado pelo Vite como módulo). */
  clientLogo: string;
  /** Caminho do logo R&M Tecnologia para o "Powered by" do footer. */
  rmtechoLogo: string;
  /** URL do site R&M para o link "Powered by". */
  rmtechoUrl: string;
};

export const branding: Branding = {
  clientName: import.meta.env.VITE_CLIENT_NAME || "Coletor de Metadados AXIS",
  primaryHex: import.meta.env.VITE_BRAND_PRIMARY_HEX || "#1e293b",
  clientLogo,
  rmtechoLogo,
  rmtechoUrl: "https://rmtecho.com.br",
};
