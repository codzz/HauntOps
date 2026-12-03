import type { Metadata } from "next";
import "./globals.css";

export const metadata: Metadata = {
  title: "HauntOps",
  description: "When production breaks, AI hunts down the ghost.",
};

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="en" className="h-full antialiased">
      <body className="min-h-full bg-background font-sans text-foreground">{children}</body>
    </html>
  );
}
