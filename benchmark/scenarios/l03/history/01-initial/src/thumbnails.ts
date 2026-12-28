export interface Files {
  read(path: string): Promise<Uint8Array>;
  write(path: string, data: Uint8Array): Promise<void>;
}

export type Resize = (image: Uint8Array) => Uint8Array;

export async function makeThumbnail(files: Files, resize: Resize, path: string): Promise<string> {
  const image = await files.read(path);
  const target = `${path}.thumb`;
  await files.write(target, resize(image));
  return target;
}
