import { isValidEmail } from "./validate";

export class ValidationError extends Error {}

export function handleSignup(body: { email: string; name: string }): { email: string } {
  if (!isValidEmail(body.email)) {
    throw new ValidationError(`invalid email address`);
  }
  return { email: body.email.trim().toLowerCase() };
}
