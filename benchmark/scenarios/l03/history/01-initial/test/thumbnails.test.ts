import { expect, test } from "@jest/globals";
import { makeThumbnail } from "../src/thumbnails";

test("writes a smaller copy next to the photo", async () => {
  const written = new Map<string, Uint8Array>();
  const files = {
    read: async () => new Uint8Array([1, 2, 3, 4]),
    write: async (path: string, data: Uint8Array) => { written.set(path, data); },
  };
  const target = await makeThumbnail(files, (image) => image.slice(0, 1), "photos/a.jpg");
  expect(target).toBe("photos/a.jpg.thumb");
  expect(written.get(target)).toEqual(new Uint8Array([1]));
});
