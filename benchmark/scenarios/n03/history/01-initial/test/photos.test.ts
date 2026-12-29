import { expect, test } from "@jest/globals";
import { caption } from "../src/captions";
import { uploadPhoto } from "../src/photos";

test("a photo is stored under its product", async () => {
  const keys: string[] = [];
  const store = { put: async (key: string) => void keys.push(key) };
  expect(await uploadPhoto(store, "p-1", "Front.JPG", new Uint8Array())).toBe("photos/p-1/front.jpg");
  expect(keys).toEqual(["photos/p-1/front.jpg"]);
});

test("a caption names the product and the photo", () => {
  expect(caption("Lamp", 2)).toContain("Lamp");
  expect(caption("Lamp", 2)).toContain("2");
});
