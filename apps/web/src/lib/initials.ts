/** Up to two initials from a person's or project's name, for an avatar. "?" when nothing usable is left. */
export function initials(name: string): string {
  const words = name.trim().split(/\s+/).filter((w) => /^[\p{L}\p{N}]/u.test(w));
  return words.slice(0, 2).map((w) => w[0]!.toUpperCase()).join("") || "?";
}

/**
 * Avatar fills, each dark enough for white initials (4.5:1 or better). A name always gets the same fill, so a
 * person or project is recognisable at a glance across the sidebar, cards and member lists.
 */
const AVATAR_TONES = [
  "bg-[#5b4fe0] text-white", // indigo, the first chart series
  "bg-[#04735c] text-white", // the brand green
  "bg-[#b9442c] text-white", // brick
  "bg-[#86408c] text-white", // plum
  "bg-[#2c68a8] text-white", // harbour blue
  "bg-[#7a5a12] text-white", // ochre
] as const;

/** A stable fill for a name, picked by a small string hash. */
export function avatarTone(key: string): string {
  let hash = 0;
  for (let i = 0; i < key.length; i++) hash = (hash * 31 + key.charCodeAt(i)) | 0;
  return AVATAR_TONES[Math.abs(hash) % AVATAR_TONES.length]!;
}
