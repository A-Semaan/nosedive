import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// The built page only talks to the app through WebView2 messages: no network, no remote code.
const csp =
  "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
  "font-src 'self'; connect-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";

// Built into the Windows app: Nosedive.Windows serves UiDist from a virtual host in WebView2.
export default defineConfig({
  plugins: [
    react(),
    {
      name: "nosedive-csp",
      apply: "build",
      transformIndexHtml: (html) =>
        html.replace("<head>", `<head>\n    <meta http-equiv="Content-Security-Policy" content="${csp}" />`),
    },
  ],
  base: "./",
  build: {
    outDir: "../src/Nosedive.Windows/UiDist",
    emptyOutDir: true,
    assetsInlineLimit: 0,
    sourcemap: false,
    target: "chrome120",
  },
});
