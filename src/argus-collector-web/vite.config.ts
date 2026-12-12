import { defineConfig } from "vite";
import react from "@vitejs/plugin-react-swc";
import path from "path";

const apiTarget = process.env.COLLECTOR_API_URL ?? "http://127.0.0.1:5080";

/**
 * Em desenvolvimento, /api e /swagger são encaminhados ao serviço local.
 * O build vai para o wwwroot do serviço, que serve a interface na mesma origem da API.
 */
export default defineConfig({
  server: {
    host: "127.0.0.1",
    port: 8080,
    proxy: {
      "/api": apiTarget,
      "/swagger": apiTarget,
    },
  },
  build: {
    outDir: path.resolve(__dirname, "../ArgusMetadataCollector/wwwroot"),
    emptyOutDir: true,
    chunkSizeWarningLimit: 1000,
  },
  plugins: [react()],
  resolve: {
    alias: {
      "@": path.resolve(__dirname, "./src"),
    },
  },
});
