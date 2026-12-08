import type { Metadata, Viewport } from "next";
// Inter with its optical-size axis (large titles get the display cut), self-hosted from the package (no font CDN, so the content security policy stays same-origin).
import "@fontsource-variable/inter/opsz.css";
import "./globals.css";
import { THEME_SCRIPT } from "@/lib/theme";

export const metadata: Metadata = {
  title: "HauntOps",
  description: "When production breaks, AI hunts down the ghost.",
};

// Browser chrome matches the frame colour of each theme.
export const viewport: Viewport = {
  themeColor: [
    { media: "(prefers-color-scheme: light)", color: "#eff1f2" },
    { media: "(prefers-color-scheme: dark)", color: "#0c0f13" },
  ],
};

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return (
    // The theme script sets the dark class before React hydrates, so the class may differ from the server render.
    <html lang="en" className="h-full antialiased" suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: THEME_SCRIPT }} />
      </head>
      <body className="min-h-full bg-frame font-sans text-[13px] leading-5 text-foreground">{children}</body>
    </html>
  );
}
