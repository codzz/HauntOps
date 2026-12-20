import { isValidEmail } from "./validate";

export function subscribe(email: string): boolean {
  return isValidEmail(email);
}
