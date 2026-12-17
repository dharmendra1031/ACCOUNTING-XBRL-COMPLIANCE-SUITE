import react from "@vitejs/plugin-react";
import tailwindcss from "@tailwindcss/vite";
import { defineConfig } from "vite";

export default defineConfig({
  server: { proxy: { "/api/v1/companies": "http://127.0.0.1:5099" } },
  plugins: [react(), tailwindcss()],
});
