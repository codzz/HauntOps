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

export async function api<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(`/api/v1${path}`, {
    ...init,
    credentials: "same-origin",
    headers: { "Content-Type": "application/json", ...init?.headers },
  });

  if (response.status === 401 && !path.startsWith("/auth/login") && !path.startsWith("/auth/demo-login")) {
    // Deliberate full navigation: this helper runs outside React, and a hard load clears client state.
    // eslint-disable-next-line @next/next/no-location-assign-relative-destination
    window.location.href = "/login";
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
  if (response.status === 204) return undefined as T;
  return (await response.json()) as T;
}

/** Field errors from the API use camelCase or PascalCase keys depending on the validator. */
export function fieldError(error: ApiError | null, field: string): string | undefined {
  if (!error) return undefined;
  const key = Object.keys(error.fieldErrors).find((k) => k.toLowerCase() === field.toLowerCase());
  return key ? error.fieldErrors[key]?.[0] : undefined;
}
