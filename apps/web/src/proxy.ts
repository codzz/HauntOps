import { NextResponse } from "next/server";
import type { NextRequest } from "next/server";

// Fast redirect for signed-out visitors. This only checks that the session cookie exists.
// The API validates the cookie on every request, so this is a convenience, not the security boundary.
export function proxy(request: NextRequest) {
  const hasSession = request.cookies.has("hauntops.auth");
  if (!hasSession) {
    const url = new URL("/login", request.url);
    // The requested page goes along, so signing in returns to it. The sign-in page only follows paths on this site.
    const here = request.nextUrl.pathname + request.nextUrl.search;
    if (here !== "/") url.searchParams.set("next", here);
    return NextResponse.redirect(url);
  }
  return NextResponse.next();
}

export const config = {
  // Everything except the signed-out pages (sign-in, first-run setup, password reset, invitations, email confirmation),
  // the API proxy, Next.js internals and static files (the brand images and app icons, so the signed-out pages can show the logo).
  matcher: ["/((?!login|setup|forgot-password|reset-password|invite|confirm-email|api|_next/static|_next/image|favicon.ico|brand/|icon|apple-icon).*)"],
};
