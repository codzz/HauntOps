import type { NextConfig } from "next";

// The browser only talks to this web app. /api/* is proxied to the ASP.NET Core API, so the
// session cookie is same-origin and no CORS or provider secrets reach the browser.
// API_BASE_URL is read when the app is built or started: http://localhost:8080 for local
// development, http://api:8080 inside Docker Compose.
const apiBaseUrl = process.env.API_BASE_URL ?? "http://localhost:8080";

// Content Security Policy for the pages. Everything is served from this origin: no CDNs, fonts or analytics.
// script-src needs 'unsafe-inline' because Next.js inlines its bootstrap and RSC payload scripts. A nonce would remove
// it but forces every page to render per request. The development server also needs 'unsafe-eval'.
// connect-src 'self' covers the /api proxy and the SignalR connection (WebSocket, SSE or long polling) on this origin.
const isDev = process.env.NODE_ENV !== "production";
const csp = [
  "default-src 'self'",
  `script-src 'self' 'unsafe-inline'${isDev ? " 'unsafe-eval'" : ""}`,
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data: blob:",
  "font-src 'self'",
  `connect-src 'self'${isDev ? " ws:" : ""}`,
  "object-src 'none'",
  "base-uri 'self'",
  "form-action 'self'",
  "frame-ancestors 'none'",
].join("; ");

const securityHeaders = [
  { key: "Content-Security-Policy", value: csp },
  { key: "X-Frame-Options", value: "DENY" },
  { key: "X-Content-Type-Options", value: "nosniff" },
  { key: "Referrer-Policy", value: "same-origin" },
  { key: "Permissions-Policy", value: "camera=(), microphone=(), geolocation=(), payment=(), usb=()" },
  { key: "Cross-Origin-Opener-Policy", value: "same-origin" },
];

const nextConfig: NextConfig = {
  output: "standalone",
  poweredByHeader: false,
  async headers() {
    // /api/* responses come from the API, which sets its own stricter headers.
    return [{ source: "/((?!api/).*)", headers: securityHeaders }];
  },
  turbopack: {
    rules: {
      "*.css": {
        loaders: ["@tailwindcss/turbopack"],
        as: "*.css",
      },
    },
  },
  async rewrites() {
    return [{ source: "/api/:path*", destination: `${apiBaseUrl}/api/:path*` }];
  },
};

export default nextConfig;
