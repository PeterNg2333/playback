// Polls stop while the tab is hidden and refetch once when it is shown again; after
// four hours the app asks whether someone is still using it, and an unanswered
// question pauses every poll an hour later until Resume. Uses Playwright's fake
// clock and an intercepted API; `npm run test:offline -- usage-limit` starts Vite for it.
import assert from "node:assert/strict";
import { mkdir } from "node:fs/promises";
import { launchBrowser } from "./browser.mjs";

const url = process.env.PLAYBACK_WEB_TEST_URL ?? "http://127.0.0.1:5174",
  folder = "output/playwright/usage-limit";
assert(/^http:\/\/127\.0\.0\.1:\d+$/.test(url));
await mkdir(folder, { recursive: true });
const id = "1".repeat(32),
  reads = [],
  errors = [];
const session = {
  id,
  title: "Usage limit lecture",
  createdAt: "2026-12-01T00:00:00Z",
  groupId: null,
  noteMarkdown: "## Notes",
  noteVersion: 1,
  noteLanguage: "en",
  translationEnabled: false,
  translationLanguage: "zh-Hant",
  transcripts: [],
  chunks: [],
  terms: [],
  termInsights: [],
  materials: [],
  currentNote: null,
  sourceGroups: [],
};
const count = (path) => reads.filter((read) => read === path).length;
const settle = () => new Promise((resolve) => setTimeout(resolve, 400));

const browser = await launchBrowser();
const context = await browser.newContext({
  viewport: { width: 1280, height: 900 },
});
await context.route(
  (url) => url.protocol === "https:" || url.hostname !== "127.0.0.1",
  (route) => route.abort(),
);
const page = await context.newPage();
page.on("pageerror", (error) => errors.push(error.message));
await page.route("**/api/**", async (route) => {
  const request = route.request(),
    path = new URL(request.url()).pathname;
  if (request.method() !== "GET") return route.abort();
  reads.push(path);
  let json;
  if (path === "/api/health")
    json = {
      mongo: true,
      gemini: false,
      jev: false,
      recordingSourceSelection: true,
    };
  else if (path === "/api/capture/status")
    json = {
      state: "idle",
      bytes: {},
      levels: {},
      autoAsr: false,
      noSoundWarning: false,
      capturedThroughMs: 0,
      lastFinalizedAtMs: 0,
      activeSegments: [],
    };
  else if (path === "/api/sessions")
    json = [{ id, title: session.title, groupId: null }];
  else if (path === "/api/groups") json = [];
  else if (path === `/api/sessions/${id}`) json = session;
  else if (path.endsWith("/activity") || path.endsWith("/conversations"))
    json = [];
  else
    return route.fulfill({
      status: 404,
      json: { error: "Unsupported usage-limit fixture endpoint" },
    });
  await route.fulfill({ json });
});
async function setVisibility(state) {
  await page.evaluate((state) => {
    Object.defineProperty(document, "visibilityState", {
      configurable: true,
      get: () => state,
    });
    document.dispatchEvent(new Event("visibilitychange"));
  }, state);
  await settle();
}
const capture = "/api/capture/status",
  selected = `/api/sessions/${id}`;
const question = page.getByRole("dialog", {
  name: "仲用緊？繼續會產生雲端費用",
});
const paused = page
  .getByRole("status")
  .filter({ hasText: "已暫停自動更新以節省費用" });

try {
  const start = new Date("2026-12-06T09:00:00Z").getTime();
  await page.clock.install({ time: start });
  await page.goto(url);
  await page
    .getByRole("banner")
    .getByRole("heading", { level: 1 })
    .getByText(session.title, { exact: true })
    .waitFor();
  await page.clock.pauseAt(start + 60_000);
  await settle();

  // Visible: the recorder status and the selected session keep polling.
  let before = count(capture);
  await page.clock.runFor(5_000);
  await settle();
  assert(count(capture) > before, "Visible tab stopped polling");
  assert(count(selected) > 0, "Selected session was never read");

  // Hidden: nothing is read, however long the tab stays hidden.
  await setVisibility("hidden");
  before = reads.length;
  await page.clock.runFor(30_000);
  await settle();
  assert.equal(reads.length, before, "Hidden tab still polled");

  // Shown again: every poll re-reads at once, before its next interval.
  const captureBefore = count(capture),
    selectedBefore = count(selected);
  await setVisibility("visible");
  assert(count(capture) > captureBefore, "Shown tab did not refresh status");
  assert(count(selected) > selectedBefore, "Shown tab did not refresh session");

  // Four hours after opening: the app asks, and polls continue while it asks.
  assert(!(await question.isVisible()), "Asked before four hours");
  await page.clock.fastForward("04:00:00");
  await question.waitFor();
  await page.screenshot({ path: `${folder}/asking.png` });
  before = count(capture);
  await page.clock.runFor(2_000);
  await settle();
  assert(count(capture) > before, "Polls stopped while asking");

  // Keep using: the four hours start again from the click.
  await question.getByRole("button", { name: "繼續使用" }).click();
  await question.waitFor({ state: "hidden" });
  await page.clock.fastForward("03:59:00");
  await settle();
  assert(!(await question.isVisible()), "Keep using did not restart the count");
  await page.clock.fastForward("00:02:00");
  await question.waitFor();

  // Five hours without an answer: paused, and no poll runs any more.
  await page.clock.fastForward("01:00:00");
  await paused.waitFor();
  await question.waitFor({ state: "hidden" });
  await page.screenshot({ path: `${folder}/paused.png` });
  await settle();
  before = reads.length;
  await page.clock.runFor(30_000);
  await page.clock.fastForward("02:00:00");
  await settle();
  assert.equal(reads.length, before, "Paused app still polled");
  // Showing the tab again does not resume a paused app.
  await setVisibility("hidden");
  await setVisibility("visible");
  assert.equal(reads.length, before, "Visibility change resumed a paused app");

  // Resume: refetch at once, then keep polling, and count four hours again.
  await paused.getByRole("button", { name: "恢復" }).click();
  await paused.waitFor({ state: "hidden" });
  await settle();
  assert(count(capture) > 0 && reads.length > before, "Resume did not refetch");
  assert(
    reads.slice(before).includes(capture) &&
      reads.slice(before).includes(selected),
    "Resume did not refetch every poll",
  );
  before = count(capture);
  await page.clock.runFor(2_000);
  await settle();
  assert(count(capture) > before, "Polls did not continue after resume");
  await page.clock.fastForward("03:59:00");
  await settle();
  assert(!(await question.isVisible()), "Resume did not restart the count");
  await page.clock.fastForward("00:02:00");
  await question.waitFor();

  assert.deepEqual(errors, []);
  console.log(
    "Usage limit check passed: hidden tab reads nothing and refreshes when shown, 4 h question, keep using restarts the count, unanswered for 1 h pauses every poll (visibility cannot resume it), Resume refetches at once and restarts the count",
  );
} finally {
  await browser.close();
}
