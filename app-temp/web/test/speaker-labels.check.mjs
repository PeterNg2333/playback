// Speaker labels and speaker tracking failures, offline: fixture routes and a fixture WebSocket stand in for the API.
// Recording must not depend on speaker tracking; see speaker-diarization.check.mjs for the real API and worker.
import assert from "node:assert/strict";
import { launchBrowser } from "./browser.mjs";

const url = process.env.PLAYBACK_WEB_TEST_URL ?? "http://127.0.0.1:5174";
assert(/^http:\/\/127\.0\.0\.1:\d+$/.test(url));
const id = "d".repeat(32);
const line = (index, startMs) => ({
  id: "t" + index,
  sessionId: id,
  sourceId: "microphone",
  startMs,
  endMs: startMs + 5000,
  original: `Line ${index}.`,
  uncertain: false,
  recordedAt: new Date(Date.UTC(2026, 9, 22) + startMs).toISOString(),
});
const speaker = {
  id: "speaker-1",
  name: "Speaker 1",
  profileId: null,
  canRemember: true,
  candidates: [],
};
const window_ = (endMs) => ({
  id: "window-" + endMs,
  sourceId: "microphone",
  endSample: endMs * 16,
  turns: [{ speakerId: speaker.id, startMs: endMs - 500, endMs }],
});
const windows = Array.from({ length: 30 }, (_, i) => window_((i + 1) * 500));
const recordingStatus = {
  state: "recording",
  sessionId: id,
  bytes: {},
  activeSegments: [],
  recordingElapsedMs: 1,
};

const browser = await launchBrowser([
  "--use-fake-device-for-media-stream",
  "--use-fake-ui-for-media-stream",
  "--autoplay-policy=no-user-gesture-required",
]);

// `speakers` is what the API offers: on, off, or missing (an API from before speaker tracking).
async function open({
  speakers,
  noteKind = "meeting",
  transcripts = [],
  native = null,
  onFrame,
}) {
  const context = await browser.newContext({
    viewport: { width: 1440, height: 1000 },
    permissions: ["microphone"],
  });
  const page = await context.newPage();
  const seen = {
    chunks: 0,
    stops: 0,
    sockets: 0,
    reads: [],
    edits: [],
    errors: [],
  };
  const session = {
    id,
    title: "Speakers",
    createdAt: "2026-10-22T00:00:00Z",
    groupId: null,
    noteKind,
    noteMarkdown: "",
    noteVersion: 0,
    noteLanguage: "en",
    translationEnabled: false,
    translationLanguage: "zh-Hant",
    transcripts,
    chunks: [],
    terms: [],
    termInsights: [],
    materials: [],
    currentNote: null,
    sourceGroups: [],
  };
  page.on("pageerror", (error) => seen.errors.push(error.message));
  await page.routeWebSocket(/\/speakers\/live\//, (socket) => {
    const connection = ++seen.sockets;
    socket.onMessage((frame) => onFrame?.(socket, frame, connection));
  });
  await page.route("**/api/**", async (route) => {
    const request = route.request(),
      address = new URL(request.url()),
      path = address.pathname;
    if (path === "/api/chunks") {
      seen.chunks++;
      return route.fulfill({
        status: 202,
        json: { id: "chunk-" + seen.chunks, status: "pending-asr" },
      });
    }
    if (path.includes("/streams/")) {
      if (request.postDataJSON().stop) seen.stops++;
      return route.fulfill({ json: { streamId: "stream" } });
    }
    if (path.includes("/speakers")) {
      if (speakers === "missing")
        seen.reads.push(path) &&
          (await route.fulfill({
            status: 404,
            json: { error: "API route not found" },
          }));
      else if (path.endsWith("/status"))
        await route.fulfill({ json: { enabled: speakers === "on" } });
      else if (request.method() === "PUT") {
        seen.edits.push(request.postDataJSON());
        await route.fulfill({
          json: [{ ...speaker, name: request.postDataJSON().name }],
        });
      } else {
        seen.reads.push(Number(address.searchParams.get("after")));
        await route.fulfill({
          json: {
            enabled: speakers === "on",
            speakers: speakers === "on" ? [speaker] : [],
            windows: speakers === "on" ? windows : [],
          },
        });
      }
      return;
    }
    if (path.endsWith("/note-kind")) {
      session.noteKind = request.postDataJSON().kind;
      return route.fulfill({ json: {} });
    }
    let json;
    if (path === "/api/health")
      json = {
        mongo: true,
        gemini: false,
        jev: false,
        recordingSourceSelection: true,
        localCapture: native !== null,
        uploadStreams: true,
      };
    else if (path === "/api/capture/status")
      json = native ?? { state: "idle", bytes: {} };
    else if (path === "/api/sessions")
      json = [{ id, title: session.title, groupId: null }];
    else if (path === "/api/groups") json = [];
    else if (path === `/api/sessions/${id}`) json = session;
    else if (path.endsWith("/activity") || path.endsWith("/conversations"))
      json = [];
    else
      return route.fulfill({ status: 404, json: { error: "Not in fixture" } });
    await route.fulfill({ json });
  });
  await page.goto(url);
  return { page, session, seen, close: () => context.close() };
}

// Records, pauses, resumes and stops in this browser. Audio must be saved whatever speaker tracking does.
async function record(name, kind, options) {
  const { page, seen, close } = await open(options);
  const recorder = page.getByTestId("recorder");
  const button = (label) =>
    recorder.getByRole("button", { name: label, exact: true });
  await button("Start recording").click();
  const dialog = page.getByRole("dialog", {
    name: "What should the notes be?",
  });
  await dialog
    .getByRole("radio", {
      name: kind === "meeting" ? /Meeting minutes/ : /Lecture/,
    })
    .check();
  await dialog
    .getByRole("button", { name: "Start recording", exact: true })
    .click();
  await recorder.getByRole("status").getByText("Recording").waitFor();
  await page.waitForTimeout(9500);
  const during = [...seen.reads],
    alerts = await page.getByRole("alert").allTextContents();
  await button("Pause recording").click();
  await recorder.getByRole("status").getByText("Paused").waitFor();
  await button("Resume recording").click();
  await page.waitForTimeout(1500);
  await button("Stop recording").click();
  await button("Start recording").waitFor();
  await page.waitForTimeout(500);
  assert.ok(seen.chunks >= 3, `${name}: ${seen.chunks} chunks uploaded`);
  assert.equal(seen.stops, 1, `${name}: Stop must close the stream once`);
  assert.deepEqual(seen.errors, [], name);
  await close();
  return { seen, during, alerts };
}

try {
  const lecture = await record("Lecture", "lecture", {
    speakers: "on",
    noteKind: "lecture",
  });
  assert.deepEqual([lecture.seen.sockets, lecture.during], [0, []]);

  const off = await record("Meeting, tracking off", "meeting", {
    speakers: "off",
  });
  assert.deepEqual([off.seen.sockets, off.alerts], [0, []]);

  const missing = await record("Meeting, older API", "meeting", {
    speakers: "missing",
  });
  assert.equal(missing.seen.sockets, 0);
  assert.deepEqual(missing.alerts, [
    "Speaker tracking is unavailable. Audio is still recording.",
  ]);

  const down = await record("Meeting, worker down", "meeting", {
    speakers: "on",
    transcripts: [line(1, 0), line(2, 9000)],
    onFrame: (socket) => socket.close({ code: 1011 }),
  });
  assert.ok(down.seen.sockets > 2, "A failed stream must reconnect");
  assert.ok(
    down.during.length <= 1,
    `Failed reconnects must not read the saved labels again: ${down.during}`,
  );

  let acknowledged = 0;
  const dropped = await record("Meeting, one dropped connection", "meeting", {
    speakers: "on",
    transcripts: [line(1, 0), line(2, 9000)],
    onFrame: (socket, frame, connection) => {
      const through = Number(frame.readBigInt64LE(0)) + (frame.length - 8) / 2;
      if (connection === 1 && through > 24_000)
        return socket.close({ code: 1011 });
      if (connection === 1) acknowledged = through;
      socket.send(JSON.stringify({ through }));
    },
  });
  assert.deepEqual(
    dropped.during.filter((after) => after > 0),
    [acknowledged],
    "A reconnect must read only the labels saved since the last reply",
  );

  // A finished meeting shows its labels in the default, combined view too.
  const finished = await open({
    speakers: "on",
    transcripts: [line(1, 0), line(2, 5000), line(3, 10_000)],
  });
  await finished.page.locator("[data-passage-sources='3']").waitFor();
  await finished.page
    .locator("[data-passage-sources='3']")
    .getByTestId("speaker-label")
    .getByText("Speaker 1")
    .waitFor();
  // Saving an unchanged name sends nothing, so it keeps following the remembered speaker.
  await finished.page.getByTestId("speaker-label").click();
  const unchanged = finished.page.getByRole("dialog", { name: "Edit speaker" });
  await unchanged.getByRole("button", { name: "Save", exact: true }).click();
  await unchanged.waitFor({ state: "hidden" });
  assert.deepEqual(finished.seen.edits, []);
  await finished.close();

  // A voice linked before its meeting moved can be suggested in the new group; one already suggested offers nothing more.
  for (const suggestedHere of [false, true]) {
    Object.assign(speaker, {
      name: "Alice",
      profileId: "voice",
      suggestedHere,
    });
    const linked = await open({
      speakers: "on",
      transcripts: [line(1, 0)],
    });
    await linked.page.getByTestId("speaker-label").first().click();
    const dialog = linked.page.getByRole("dialog", { name: "Edit speaker" });
    const offer = dialog.getByRole("checkbox", {
      name: "Also suggest this voice here",
    });
    if (suggestedHere)
      assert.equal(await dialog.getByRole("checkbox").count(), 0);
    else {
      await offer.check();
      await dialog.getByRole("button", { name: "Save", exact: true }).click();
      await dialog.waitFor({ state: "hidden" });
      assert.deepEqual(linked.seen.edits, [{ name: "Alice", remember: true }]);
    }
    await linked.close();
  }
  Object.assign(speaker, { name: "Speaker 1", profileId: null });
  delete speaker.suggestedHere;

  // An open editor survives its row becoming part of a passage while recording goes on.
  const editing = await open({
    speakers: "on",
    native: recordingStatus,
    transcripts: [line(1, 0), line(2, 5000)],
  });
  await editing.page
    .getByTestId("transcript-row")
    .first()
    .getByTestId("speaker-label")
    .click();
  const editor = editing.page.getByRole("dialog", { name: "Edit speaker" });
  await editor.getByRole("textbox", { name: "Name" }).fill("Alice");
  editing.session.transcripts.push(line(3, 95_000));
  await editing.page.locator("[data-passage-sources='2']").waitFor();
  assert.equal(
    await editor.getByRole("textbox", { name: "Name" }).inputValue(),
    "Alice",
  );
  await editor.getByRole("button", { name: "Save", exact: true }).click();
  await editor.waitFor({ state: "hidden" });
  await editing.page
    .locator("[data-passage-sources='2']")
    .getByTestId("speaker-label")
    .getByText("Alice")
    .waitFor();
  assert.deepEqual(editing.seen.edits, [{ name: "Alice", remember: false }]);
  const polled = editing.seen.reads.length;
  await editing.page.waitForTimeout(3000);
  assert.ok(
    editing.seen.reads.length > polled,
    "The Windows recorder's labels must keep updating while tracking is on",
  );
  await editing.close();

  // Windows recorder: without speaker tracking there is nothing to poll for.
  for (const speakers of ["off", "missing"]) {
    const native = await open({
      speakers,
      native: recordingStatus,
      transcripts: [line(1, 0)],
    });
    await native.page.waitForTimeout(6000);
    assert.ok(
      native.seen.reads.length <= 2,
      `Speakers ${speakers}: ${native.seen.reads.length} reads in 6 s`,
    );
    await native.close();
  }
  console.log(
    "Speaker label checks passed: recording beside tracking that is off, missing, failing or reconnecting; labels on combined passages; editor kept while rows change; unchanged names; Windows recorder polling",
  );
} finally {
  await browser.close();
}
