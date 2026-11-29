import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { readFileSync } from "node:fs";
import { once } from "node:events";

// Runs against the isolated development API with the public four-speaker reference recording.
const base = "http://127.0.0.1:5079";
const wave = readFileSync(process.argv[2]);
assert.equal(wave.toString("ascii", 0, 4), "RIFF");
let pcm;
for (let offset = 12; offset + 8 < wave.length;) {
  const size = wave.readUInt32LE(offset + 4);
  if (wave.toString("ascii", offset, offset + 4) === "data") {
    pcm = wave.subarray(offset + 8, offset + 8 + size);
    break;
  }
  offset += 8 + size + (size % 2);
}
assert.ok(pcm?.length > 54 * 32000, "Expected the 56.9-second PCM16 reference recording");

const call = async (method, path, body) => {
  const response = await fetch(base + "/api" + path, {
    method,
    headers: { "Content-Type": "application/json" },
    body: body ? JSON.stringify(body) : undefined,
    signal: AbortSignal.timeout(10000),
  });
  const text = await response.text();
  assert.ok(response.ok, `${method} ${path}: ${response.status} ${text}`);
  return text ? JSON.parse(text) : null;
};

const sendVoice = async (id, recording, fromSeconds, toSeconds, startSample) => {
  const socket = new WebSocket(`ws://127.0.0.1:5079/api/sessions/${id}/speakers/live/microphone?mode=meeting&recording=${recording}`);
  await once(socket, "open", { signal: AbortSignal.timeout(5000) });
  const spans = [];
  try {
    for (let offset = fromSeconds * 32000; offset < toSeconds * 32000; offset += 16000) {
      const voice = pcm.subarray(offset, Math.min(offset + 16000, toSeconds * 32000));
      const frame = Buffer.alloc(8 + voice.length);
      frame.writeBigInt64LE(BigInt(startSample), 0);
      voice.copy(frame, 8);
      const receive = once(socket, "message", { signal: AbortSignal.timeout(8000) });
      socket.send(frame);
      const [event] = await receive;
      const message = JSON.parse(event.data);
      startSample += voice.length / 2;
      assert.equal(message.through, startSample);
      for (const turn of message.window?.turns ?? []) spans.push(turn);
    }
  } finally {
    socket.close();
    await once(socket, "close", { signal: AbortSignal.timeout(5000) });
  }
  const durations = new Map();
  for (const turn of spans) if (turn.speakerId) durations.set(turn.speakerId,
    (durations.get(turn.speakerId) ?? 0) + turn.endMs - turn.startMs);
  const [strongest] = [...durations].sort((a, b) => b[1] - a[1]);
  assert.ok(strongest?.[0], "Expected a speaker ID from the audio");
  return strongest[0];
};

const group = await call("POST", "/groups", { name: "Speaker replay group" });
const otherGroup = await call("POST", "/groups", { name: "Other replay group" });
const first = await call("POST", "/sessions", { title: "Speaker replay A", groupId: group.id });
assert.equal((await call("GET", `/sessions/${first.id}/speakers/status`)).enabled, true);
const recording = randomUUID().replaceAll("-", "");
const alice = await sendVoice(first.id, recording, 1, 6.5, 0);
const bob = await sendVoice(first.id, recording, 7.2, 10.5, 10 * 16000);
assert.notEqual(alice, bob);
const returning = await sendVoice(first.id, recording, 52.65, 54.6, 15 * 60 * 16000);
assert.equal(returning, alice, "A must retain her ID after a reconnect at the 15-minute mark");

const original = await call("GET", `/sessions/${first.id}/speakers`);
await sendVoice(first.id, recording, 1, 6.5, 0);
const retried = await call("GET", `/sessions/${first.id}/speakers`);
assert.equal(retried.windows.length, original.windows.length, "Retry must not duplicate saved windows");
await call("PUT", `/sessions/${first.id}/speakers/${alice}`, { name: "Alice", remember: true });
const persisted = await call("GET", `/sessions/${first.id}/speakers`);
const profile = persisted.speakers.find(speaker => speaker.id === alice);
assert.equal(profile.name, "Alice");
assert.ok(profile.profileId);
assert.deepEqual(await call("GET", `/groups/${group.id}/speakers`), [{ id: profile.profileId, name: "Alice" }]);
assert.deepEqual(await call("GET", `/groups/${otherGroup.id}/speakers`), []);
await call("PUT", `/groups/${group.id}/speakers/${profile.profileId}`, { name: "Alice Chen" });
const renamed = await call("GET", `/sessions/${first.id}/speakers`);
assert.equal(renamed.speakers.find(speaker => speaker.id === alice).name, "Alice Chen");

const second = await call("POST", "/sessions", { title: "Speaker replay B", groupId: group.id });
const nextAlice = await sendVoice(second.id, randomUUID().replaceAll("-", ""), 52.5, 54.6, 0);
const candidates = (await call("GET", `/sessions/${second.id}/speakers`)).speakers.find(speaker => speaker.id === nextAlice).candidates;
assert.equal(candidates[0]?.id, profile.profileId);
assert.equal(candidates[0]?.name, "Alice Chen");
await call("PUT", `/sessions/${second.id}/speakers/${nextAlice}`, { name: "Alice Chen", profileId: profile.profileId, remember: false });
const confirmed = await call("GET", `/sessions/${second.id}/speakers`);
assert.equal(confirmed.speakers.find(speaker => speaker.id === nextAlice).profileId, profile.profileId);
await call("PUT", `/sessions/${second.id}/group`, { groupId: otherGroup.id });
const moved = (await call("GET", `/sessions/${second.id}/speakers`)).speakers.find(speaker => speaker.id === nextAlice);
assert.equal(moved.name, "Alice Chen");
assert.equal(moved.profileId, profile.profileId, "A moved meeting keeps its link");
assert.equal(moved.suggestedHere, false);
assert.deepEqual(moved.candidates, []);
await call("PUT", `/speakers/${profile.profileId}`, { groupIds: [group.id, otherGroup.id] });
assert.equal((await call("GET", `/sessions/${second.id}/speakers`)).speakers.find(speaker => speaker.id === nextAlice).suggestedHere, true);
await call("PUT", `/speakers/${profile.profileId}`, { groupIds: [group.id] });
await call("PUT", `/sessions/${second.id}/group`, { groupId: null });
const ungrouped = (await call("GET", `/sessions/${second.id}/speakers`)).speakers.find(speaker => speaker.id === nextAlice);
assert.equal(ungrouped.name, "Alice Chen");
assert.deepEqual(ungrouped.candidates, []);
console.log(JSON.stringify({ result: "passed", firstSession: first.id, secondSession: second.id,
  speaker: nextAlice, profileId: profile.profileId, candidateSimilarity: candidates[0].score }));
