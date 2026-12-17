/**
 * Configuração de marca (branding) do Argus Collector.
 *
 * Toda customização visual passa por aqui. Os valores vêm do `.env.local`
 * para que o mesmo build sirva múltiplos clientes só trocando o env file
 * — não é necessário recompilar quando a marca muda.
 */

import clientLogo from "@/assets/argus-collector-icon.png";
import rmtechoLogo from "@/assets/rmtecho-logo.png";

export type Branding = {
  /** Nome do cliente exibido no header e <title>. */
  clientName: string;
  /** Cor primária em hex (para uso fora do Tailwind, ex: charts). Padrão: azul R&M. */
  primaryHex: string;
  /** Cor de destaque em hex (faixa do cabeçalho, item ativo). Padrão: laranja R&M. */
  accentHex: string;
  /** Caminho do logo do cliente (carregado pelo Vite como módulo). */
  clientLogo: string;
  /** Caminho do logo R&M Tecnologia para o "Powered by" do footer. */
  rmtechoLogo: string;
  /** URL do site R&M para o link "Powered by". */
  rmtechoUrl: string;
};

export const branding: Branding = {
  clientName: import.meta.env.VITE_CLIENT_NAME || "Argus Collector",
  primaryHex: import.meta.env.VITE_BRAND_PRIMARY_HEX || "#0F2840",
  accentHex: import.meta.env.VITE_BRAND_ACCENT_HEX || "#FC5201",
  clientLogo,
  rmtechoLogo,
  rmtechoUrl: "https://rmtecho.com.br",
};
