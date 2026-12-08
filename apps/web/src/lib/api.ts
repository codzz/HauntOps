export class ApiError extends Error {
  constructor(
    public status: number,
    message: string,
    public fieldErrors: Record<string, string[]> = {},
  ) {
    super(message);
  }
}

interface ProblemDetails {
  title?: string;
  detail?: string;
  errors?: Record<string, string[]>;
}

let signingOut = false;

/** Call before signing out, so requests that fail afterwards do not send the user back to the page they left. */
export function markSigningOut(): void {
  signingOut = true;
}

export interface RequestOptions {
  /**
   * For background polls: a 401 throws without sending the page to the sign-in screen. A poll can race a password
   * change (its old cookie is refused while the new one is on its way); the user's next action notices a real sign-out.
   */
  background?: boolean;
}

/** Sends the request and turns 401 and error responses into `ApiError`. Returns the successful response unread. */
async function request(path: string, init?: RequestInit, options?: RequestOptions): Promise<Response> {
  const response = await fetch(`/api/v1${path}`, {
    ...init,
    credentials: "same-origin",
    headers: { "Content-Type": "application/json", ...init?.headers },
  });

  // A new sign-in starts a new session, so a later expiry returns to the page again.
  if (response.ok && (path.startsWith("/auth/login") || path.startsWith("/auth/demo-login"))) signingOut = false;

  if (response.status === 401 && options?.background) throw new ApiError(401, "Your session has ended. Please sign in again.");
  if (response.status === 401 && !path.startsWith("/auth/login") && !path.startsWith("/auth/demo-login")) {
    // Deliberate full navigation: this helper runs outside React, and a hard load clears client state.
    // The current page goes along, so signing in again returns to it instead of the overview.
    // After signing out on purpose there is nothing to return to (requests still in flight get 401 too).
    const here = signingOut ? "/login" : window.location.pathname + window.location.search + window.location.hash;
    window.location.href = here.startsWith("/login") ? "/login" : `/login?next=${encodeURIComponent(here)}`;
    throw new ApiError(401, "Your session has ended. Please sign in again.");
  }
  if (!response.ok) {
    let problem: ProblemDetails = {};
    try {
      problem = (await response.json()) as ProblemDetails;
    } catch {
      // response had no JSON body
    }
    const message =
      (response.status === 429 ? "Too many attempts. Wait a minute and try again." : undefined) ??
      problem.detail ??
      (problem.errors ? "Please correct the highlighted fields." : undefined) ??
      problem.title ??
      `Request failed (${response.status}).`;
    throw new ApiError(response.status, message, problem.errors ?? {});
  }
  return response;
}

export async function api<T>(path: string, init?: RequestInit, options?: RequestOptions): Promise<T> {
  const response = await request(path, init, options);
  if (response.status === 204) return undefined as T;
  // Some answers (for example 202 Accepted) have no body.
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

/**
 * GETs a list endpoint that returns a JSON array and its total in the `X-Total-Count` header.
 * Falls back to the number of items when the header is missing.
 */
export async function apiPage<T>(path: string, options?: RequestOptions): Promise<{ total: number; items: T[] }> {
  const response = await request(path, undefined, options);
  const items = (await response.json()) as T[];
  const header = Number.parseInt(response.headers.get("X-Total-Count") ?? "", 10);
  return { total: Number.isFinite(header) && header >= 0 ? header : items.length, items };
}

/** Field errors from the API use camelCase or PascalCase keys depending on the validator. */
export function fieldError(error: ApiError | null, field: string): string | undefined {
  if (!error) return undefined;
  const key = Object.keys(error.fieldErrors).find((k) => k.toLowerCase() === field.toLowerCase());
  return key ? error.fieldErrors[key]?.[0] : undefined;
}
