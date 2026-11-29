import assert from "node:assert/strict";
import { launchBrowser } from "./browser.mjs";

// Uses the isolated real API, MongoDB and local ONNX worker. ASR is exercised via a seeded transcript.
const origin = "http://127.0.0.1:5187";
const wav = process.argv[2];
const settingsScreenshot = process.argv[3];
assert.ok(
  wav,
  "Pass the public four-speaker WAV used by the local worker check",
);
const request = async (path, method = "GET", body) => {
  const response = await fetch(`${origin}/api${path}`, {
    method,
    headers: { "Content-Type": "application/json" },
    body: body ? JSON.stringify(body) : undefined,
    signal: AbortSignal.timeout(5000),
  });
  const text = await response.text();
  assert.ok(response.ok, `${method} ${path}: ${response.status} ${text}`);
  return text ? JSON.parse(text) : null;
};

const title = `E2E demo speaker verification ${Date.now()}`;
const groupName = `Speaker settings ${Date.now()}`;
const alice = `Meeting Alice ${Date.now()}`;
const transcript = "Synthetic speaker verification transcript.";
const group = await request("/groups", "POST", { name: groupName });
const { id } = await request("/sessions", "POST", { title, groupId: group.id });
const browser = await launchBrowser([
  "--use-fake-device-for-media-stream",
  "--use-fake-ui-for-media-stream",
  `--use-file-for-fake-audio-capture=${wav}`,
]);
try {
  const context = await browser.newContext({ permissions: ["microphone"] });
  const page = await context.newPage();
  await page.goto(origin);
  await page.getByText(title, { exact: true }).first().click();
  const recorder = page.getByTestId("recorder");
  const kind = recorder.getByRole("combobox", { name: "Recorder" });
  if (await kind.count()) await kind.selectOption("browser");
  await recorder
    .getByRole("button", { name: "Start recording", exact: true })
    .click();
  const start = page.getByRole("dialog");
  await start.getByRole("radio", { name: /Meeting minutes/ }).check();
  await start
    .getByRole("button", { name: "Start recording", exact: true })
    .click();
  const activeLabel = page
    .getByTestId("live-row")
    .getByTestId("speaker-label")
    .first();
  await activeLabel.waitFor({ timeout: 20_000 });
  assert.match(await activeLabel.textContent(), /^Speaker \d+$/);
  await recorder
    .getByRole("button", { name: "Stop recording", exact: true })
    .click();

  let chunk;
  for (let attempt = 0; attempt < 40 && !chunk; attempt++) {
    const session = await request(`/sessions/${id}`);
    chunk = session.chunks.find((item) => item.sourceId === "microphone");
    if (!chunk) await new Promise((resolve) => setTimeout(resolve, 250));
  }
  assert.ok(chunk, "Expected the browser to save its recorded WAV");
  await request(`/testing/sessions/${id}/transcripts`, "POST", {
    chunkId: chunk.id,
    text: transcript,
  });

  await page.reload();
  await page.getByText(title, { exact: true }).first().click();
  const row = page
    .getByTestId("transcript-row")
    .filter({ hasText: transcript });
  await row.getByTestId("speaker-label").first().click({ timeout: 15_000 });
  const editor = page.getByRole("dialog", { name: "Edit speaker" });
  await editor.getByRole("textbox", { name: "Name", exact: true }).fill(alice);
  await editor
    .getByRole("checkbox", { name: "Remember this voice for future meetings" })
    .check();
  await editor.getByRole("button", { name: "Save", exact: true }).click();
  await row.getByRole("button", { name: alice, exact: true }).waitFor();
  await page.reload();
  await page.getByText(title, { exact: true }).first().click();
  await row.getByRole("button", { name: alice, exact: true }).waitFor();

  await page
    .getByRole("button", { name: `Group settings for ${groupName}` })
    .click();
  const settings = page.getByRole("dialog", {
    name: `Group settings · ${groupName}`,
  });
  const speakers = settings.getByRole("tabpanel", { name: "Speakers" });
  await speakers.getByRole("button", { name: `Rename ${alice}` }).click();
  await speakers.getByRole("textbox", { name: "Name" }).fill(`${alice} Chen`);
  await speakers.getByRole("button", { name: "Save", exact: true }).click();
  await speakers.getByText(`${alice} Chen`, { exact: true }).waitFor();
  if (settingsScreenshot) await page.screenshot({ path: settingsScreenshot });
  await settings.getByRole("button", { name: "Close dialog" }).click();
  await row
    .getByRole("button", { name: `${alice} Chen`, exact: true })
    .waitFor();
  await page.reload();
  await page.getByText(title, { exact: true }).first().click();
  await row
    .getByRole("button", { name: `${alice} Chen`, exact: true })
    .waitFor();
  console.log(
    "Browser speaker checks passed: live PCM label, saved transcript rename, group rename, and reload",
  );
} finally {
  await browser.close();
}
