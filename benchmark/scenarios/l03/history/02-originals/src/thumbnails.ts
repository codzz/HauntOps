export interface Files {
  read(path: string): Promise<Uint8Array>;
  write(path: string, data: Uint8Array): Promise<void>;
}

export type Resize = (image: Uint8Array) => Uint8Array;

export async function makeThumbnail(files: Files, resize: Resize, path: string): Promise<string> {
  const image = await files.read(path);
  // Work on a copy, so a failed resize never damages the original.
  await files.write(`/tmp/originals/${Date.now()}-${path.replaceAll("/", "_")}`, image);
  const target = `${path}.thumb`;
  await files.write(target, resize(image));
  return target;
}
