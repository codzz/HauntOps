// Records the README demo (docs/assets/demo.gif) from a running demo-profile stack. DEMO DATA only.
// Needs ffmpeg on PATH. Start the demo first, then from apps/web:
//   node video/record-demo.mjs                 (E2E_BASE_URL overrides http://127.0.0.1:3000)
// Run one investigation first: it warms the test sandbox, so the recorded one takes seconds instead of minutes.
// Everything shown is the real app. Only the pointer and the captions are drawn on top. It plays in real time, except while the
// tests run: nothing on the page changes then, so that wait plays faster, and the caption says so.
import { spawnSync } from "node:child_process";
import { copyFileSync, mkdirSync, mkdtempSync, rmSync, statSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const { chromium } = createRequire(path.join(process.cwd(), "package.json"))("@playwright/test");

const BASE_URL = process.env.E2E_BASE_URL ?? "http://127.0.0.1:3000";
const INCIDENT = "Checkout returns HTTP 500 after latest deploy (DEMO DATA)";
const SIZE = { width: 1280, height: 720 };
const WAIT_SPEED = 5;
const MAX_GIF_BYTES = 10 * 1024 * 1024; // GitHub's limit for README images
const here = path.dirname(fileURLToPath(import.meta.url));
const assets = path.resolve(process.env.DEMO_OUT_DIR ?? path.join(here, "../../../docs/assets"));
const frameDir = mkdtempSync(path.join(tmpdir(), "hauntops-demo-"));

const now = () => Date.now() / 1000;

/** Draws the pointer and caption; runs in the page again after every full load. */
function overlay() {
  const install = () => {
    if (document.getElementById("demo-pointer")) return;
    const pointer = document.createElement("div");
    pointer.id = "demo-pointer";
    pointer.style.cssText =
      "position:fixed;left:640px;top:360px;width:22px;height:22px;margin:-11px 0 0 -11px;border-radius:50%;" +
      "background:rgba(4,120,87,.35);border:2px solid #047857;z-index:99999;pointer-events:none;transition:transform .15s";
    const caption = document.createElement("div");
    caption.id = "demo-caption";
    caption.style.cssText =
      "position:fixed;left:50%;bottom:18px;transform:translateX(-50%);padding:9px 18px;border-radius:8px;" +
      "background:#0b1f2a;color:#fff;font:500 17px system-ui,sans-serif;z-index:99998;pointer-events:none;white-space:nowrap";
    caption.hidden = true;
    document.body.append(caption, pointer);
    addEventListener("mousemove", (e) => {
      pointer.style.left = `${e.clientX}px`;
      pointer.style.top = `${e.clientY}px`;
    }, true);
    addEventListener("mousedown", () => { pointer.style.transform = "scale(.6)"; }, true);
    addEventListener("mouseup", () => { pointer.style.transform = ""; }, true);
  };
  if (document.body) install();
  else addEventListener("DOMContentLoaded", install);
}

const say = (page, text) =>
  page.evaluate((t) => {
    const el = document.getElementById("demo-caption");
    el.textContent = t;
    el.hidden = false;
  }, text);

async function click(page, locator) {
  const box = await locator.boundingBox();
  if (!box) throw new Error("Nothing to click: the element is not visible.");
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2, { steps: 12 });
  await page.waitForTimeout(350);
  await page.mouse.down();
  await page.waitForTimeout(90);
  await page.mouse.up();
}

/** Scrolls <main> smoothly so the card that holds the element sits just under the sticky header. */
async function scrollToCard(page, locator) {
  await locator.evaluate((el) => {
    const main = el.closest("main");
    const card = el.closest("li") ?? el;
    const header = main.querySelector("header")?.getBoundingClientRect().height ?? 64;
    main.scrollBy({ top: card.getBoundingClientRect().top - main.getBoundingClientRect().top - header - 16, behavior: "smooth" });
  });
  await page.waitForTimeout(900);
}

function ffmpeg(args) {
  const run = spawnSync("ffmpeg", ["-y", "-v", "error", ...args], { encoding: "utf8" });
  if (run.status !== 0) throw new Error(`ffmpeg failed: ${run.stderr || run.error}`);
}

async function record() {
  const browser = await chromium.launch();
  const frames = [];
  const wait = { from: Infinity, to: Infinity };
  try {
    const page = await browser.newPage({ viewport: SIZE, colorScheme: "light", timezoneId: "UTC" });
    await page.addInitScript(overlay);
    await page.goto(`${BASE_URL}/login`);
    await page.getByRole("button", { name: "Explore the demo" }).click();
    await page.getByRole("heading", { name: "Overview" }).waitFor({ state: "attached" });
    await page.goto(`${BASE_URL}/incidents`);
    const incident = page.getByRole("main").getByRole("link", { name: INCIDENT }).first();
    await incident.waitFor();

    const cdp = await page.context().newCDPSession(page);
    cdp.on("Page.screencastFrame", ({ data, sessionId }) => {
      const file = path.join(frameDir, `${String(frames.length).padStart(5, "0")}.png`);
      writeFileSync(file, Buffer.from(data, "base64"));
      frames.push({ file, at: now() });
      cdp.send("Page.screencastFrameAck", { sessionId }).catch(() => {}); // the page may already be closing
    });
    await cdp.send("Page.startScreencast", { format: "png" });

    await say(page, "Simulated demo data: checkout fails after a deploy");
    await page.waitForTimeout(2200);
    await click(page, incident);
    const investigate = page.getByRole("button", { name: /^Investigate( again)?$/ });
    await investigate.waitFor();
    await say(page, "One click starts the investigation");
    await page.waitForTimeout(1200);
    await click(page, investigate);

    const timeline = page.getByRole("list", { name: "Investigation timeline" });
    const done = timeline.getByText("Investigation completed", { exact: true });
    await done.waitFor({ state: "hidden" }); // an earlier run's timeline may still be on screen
    await timeline.getByText("Triage started", { exact: true }).waitFor({ timeout: 60_000 });
    await say(page, "Logs, code, commits, then your tests");
    const deadline = now() + 480;
    while (!(await done.isVisible())) {
      if (now() > deadline) throw new Error("The investigation did not complete within 8 minutes.");
      if (wait.from === Infinity && (await timeline.getByText("Test runner started", { exact: true }).isVisible())) {
        await say(page, `Your tests run at the commit and at its parent (shown ${WAIT_SPEED}× faster)`);
        wait.from = now();
      }
      await timeline.getByRole("listitem").last().evaluate((el) => el.scrollIntoView({ block: "end", behavior: "smooth" }));
      await page.waitForTimeout(400);
    }
    wait.to = now();
    await page.waitForTimeout(1000);

    await page.locator("main").evaluate((m) => { m.scrollTop = 0; });
    await click(page, page.getByRole("tab", { name: "Evidence", exact: true }));
    const evidence = page.getByRole("region", { name: "Evidence" });
    const frame = evidence.getByText(/^Stack frame maps to OrderService\.Mapping\.OrderMapper\.ToShippingAddress/);
    await frame.waitFor();
    await say(page, "The failing stack frame, mapped to its source");
    await scrollToCard(page, frame);
    await page.waitForTimeout(3500);
    await say(page, "The commit that changed it, just before the errors began");
    await scrollToCard(page, evidence.getByText(/^Commit 0c2c170d7c: /).first());
    await page.waitForTimeout(3500);
    await say(page, "Your tests fail at that commit and pass at its parent");
    await scrollToCard(page, evidence.getByText(/^Tests fail at [0-9a-f]{10} and pass at its parent/));
    await page.waitForTimeout(4200);

    await page.locator("main").evaluate((m) => { m.scrollTop = 0; });
    await click(page, page.getByRole("tab", { name: "Root cause analysis", exact: true }));
    await page.getByRole("region", { name: "Hypotheses" }).getByRole("listitem").first().waitFor();
    await say(page, "Ranked explanations, scored from that evidence");
    await scrollToCard(page, page.getByRole("tab", { name: "Root cause analysis", exact: true }));
    await page.waitForTimeout(4500);

    await click(page, page.getByRole("tab", { name: "Report", exact: true }));
    await page.getByRole("region", { name: "Report" }).getByText(/^Leading hypothesis: code change/).waitFor();
    await say(page, "A report where every claim cites its evidence");
    await page.waitForTimeout(4500);
    await cdp.send("Page.stopScreencast");
    frames.push({ file: frames.at(-1).file, at: now() });
  } finally {
    await browser.close();
  }
  return frames.map((f, i) => ({ file: f.file, seconds: played(f.at, frames[i + 1]?.at ?? f.at, wait) }));
}

/** How long a frame is shown: the part inside the wait counts for less. */
function played(start, end, wait) {
  const waited = Math.max(0, Math.min(end, wait.to) - Math.max(start, wait.from));
  return Math.max(0.001, end - start - waited + waited / WAIT_SPEED);
}

function encode(frames) {
  const list = frames.slice(0, -1).flatMap((f) => [`file '${f.file.replaceAll("\\", "/")}'`, `duration ${f.seconds.toFixed(4)}`]);
  const concat = path.join(frameDir, "frames.txt");
  writeFileSync(concat, [...list, `file '${frames.at(-1).file.replaceAll("\\", "/")}'`].join("\n"));

  mkdirSync(assets, { recursive: true });
  const input = ["-f", "concat", "-safe", "0", "-i", concat];
  const gif = path.join(assets, "demo.gif");
  ffmpeg([...input, "-filter_complex",
    "fps=10,split[a][b];[a]palettegen=max_colors=128:stats_mode=diff[p];[b][p]paletteuse=dither=none:diff_mode=rectangle", gif]);
  ffmpeg([...input, "-vf", "fps=30,format=yuv420p", "-c:v", "libx264", "-crf", "18", "-movflags", "+faststart",
    path.join(frameDir, "demo.mp4")]);
  return { gif, mp4: path.join(frameDir, "demo.mp4"), seconds: frames.reduce((sum, f) => sum + f.seconds, 0) };
}

const result = encode(await record());
const bytes = statSync(result.gif).size;
if (process.env.DEMO_MP4) copyFileSync(result.mp4, process.env.DEMO_MP4);
rmSync(frameDir, { recursive: true, force: true });
console.log(`${result.gif}: ${(bytes / 1048576).toFixed(1)} MB, ${result.seconds.toFixed(0)} s`);
if (bytes > MAX_GIF_BYTES) {
  console.error("The GIF is over GitHub's 10 MB limit for README images.");
  process.exitCode = 1;
}
