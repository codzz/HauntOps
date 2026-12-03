import type { NextConfig } from "next";

// The browser only talks to this web app. /api/* is proxied to the ASP.NET Core API, so the
// session cookie is same-origin and no CORS or provider secrets reach the browser.
// API_BASE_URL is read when the app is built or started: http://localhost:8080 for local
// development, http://api:8080 inside Docker Compose.
const apiBaseUrl = process.env.API_BASE_URL ?? "http://localhost:8080";

const nextConfig: NextConfig = {
  output: "standalone",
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
