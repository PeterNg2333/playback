import { focusManager } from "@tanstack/react-query";
import { create } from "zustand";

// Every poll keeps the Cloud Run instance awake, and each awake hour is billed.
// After this long since the app opened or the user last confirmed, ask whether
// someone is still using it…
export const ASK_AFTER_MS = 4 * 60 * 60 * 1000;
// …and stop automatic updates if nobody answers within this long.
export const PAUSE_UNANSWERED_AFTER_MS = 60 * 60 * 1000;

// active: polls run while the page is visible. asking: the "still here?" dialog is
// shown and polls still run. paused: no polls or automatic refetches until resumed.
export type UsagePhase = "active" | "asking" | "paused";

export const useUsageLimit = create<{ phase: UsagePhase; since: number }>(
  () => ({ phase: "active", since: Date.now() }),
);

let deadline: ReturnType<typeof setTimeout> | undefined;

// Moves to the phase the clock has reached and waits for the next deadline. Timers
// in background tabs or across sleep can fire late, so the phase is worked out
// from the time elapsed rather than from which timer fired.
function advance() {
  const { phase, since } = useUsageLimit.getState();
  const elapsed = Date.now() - since;
  const next: UsagePhase =
    phase === "paused" || elapsed >= ASK_AFTER_MS + PAUSE_UNANSWERED_AFTER_MS
      ? "paused"
      : elapsed >= ASK_AFTER_MS
        ? "asking"
        : "active";
  if (next !== phase) useUsageLimit.setState({ phase: next });
  clearTimeout(deadline);
  if (next === "paused") return;
  const wait =
    (next === "active"
      ? ASK_AFTER_MS
      : ASK_AFTER_MS + PAUSE_UNANSWERED_AFTER_MS) - elapsed;
  deadline = setTimeout(advance, wait);
}

// The user answered the dialog, or pressed Resume: start counting again from now.
// Leaving "paused" makes the page count as focused again, so every poll refetches
// at once (see watchUsageLimit).
export function keepUsing() {
  useUsageLimit.setState({ phase: "active", since: Date.now() });
  advance();
}

// TanStack Query runs refetchInterval polls and focus refetches only while its
// focusManager reports focus. Focus here means: the tab is visible and automatic
// updates are not paused. Hiding the tab or pausing stops every poll; showing the
// tab again or resuming refetches each poll once (refetchOnWindowFocus "always").
export function watchUsageLimit() {
  advance();
  focusManager.setEventListener((setFocused) => {
    const update = () => {
      advance();
      setFocused(
        document.visibilityState === "visible" &&
          useUsageLimit.getState().phase !== "paused",
      );
    };
    document.addEventListener("visibilitychange", update);
    const unsubscribe = useUsageLimit.subscribe((state, previous) => {
      if (state.phase !== previous.phase) update();
    });
    update();
    return () => {
      document.removeEventListener("visibilitychange", update);
      unsubscribe();
    };
  });
}
