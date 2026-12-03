import { NextResponse } from "next/server";
import type { NextRequest } from "next/server";

// Fast redirect for signed-out visitors. This only checks that the session cookie exists.
// The API validates the cookie on every request, so this is a convenience, not the security boundary.
export function proxy(request: NextRequest) {
  const hasSession = request.cookies.has("hauntops.auth");
  if (!hasSession) {
    const url = new URL("/login", request.url);
    return NextResponse.redirect(url);
  }
  return NextResponse.next();
}

export const config = {
  // Everything except the login page, the API proxy, Next.js internals and static files.
  matcher: ["/((?!login|api|_next/static|_next/image|favicon.ico).*)"],
};
