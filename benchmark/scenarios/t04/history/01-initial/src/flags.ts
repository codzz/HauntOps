import flags from "../config/flags.json";

export function isEnabled(name: keyof typeof flags): boolean {
  return flags[name] === true;
}
