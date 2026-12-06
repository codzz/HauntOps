"use client";

/**
 * Last resort when the root layout itself fails. It renders its own document without the app's styles, so it keeps to
 * plain HTML with a few inline styles, in both colour schemes.
 */
export default function GlobalError({ retry }: { error: unknown; retry: () => void }) {
  return (
    <html lang="en">
      <body style={{ fontFamily: "system-ui, sans-serif", margin: 0, padding: "12vh 24px", colorScheme: "light dark" }}>
        <title>HauntOps: something went wrong</title>
        <main style={{ maxWidth: 420, margin: "0 auto" }}>
          <h1 style={{ fontSize: 20, margin: "0 0 8px" }}>HauntOps could not load</h1>
          <p style={{ margin: "0 0 16px", opacity: 0.75 }}>Something went wrong while starting the page. Try again, or reload in a moment.</p>
          <button type="button" onClick={() => retry()} style={{ padding: "6px 12px", fontSize: 14, cursor: "pointer" }}>Try again</button>
        </main>
      </body>
    </html>
  );
}
