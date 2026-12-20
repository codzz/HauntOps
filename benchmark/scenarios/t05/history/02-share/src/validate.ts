// Shared by signup, profile and newsletter forms.
const EMAIL = /^[a-z0-9._-]+@[a-z0-9.-]+\.[a-z]{2,}$/i;

export function isValidEmail(value: string): boolean {
  return EMAIL.test(value.trim());
}
