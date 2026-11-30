import type { Dispatch, SetStateAction } from "react";
import { create } from "zustand";
import { useCallback } from "react";
import type { RecorderKind, RecordingMode } from "./backend/schemas";
import type { SpeakerLabel } from "./backend/speakers";

// Browser-only UI state. Data read from the API lives in the TanStack Query cache.
export type View = "notes" | "transcript";
export type NoteMode = "preview" | "markdown" | "draft";
export type Selection = {
  transcriptId: string;
  text: string;
  startMs: number;
  endMs: number;
};
export type TextDialogState =
  | { kind: "session"; groupId: string | null }
  | { kind: "group" }
  | { kind: "rename-group"; id: string; current: string };

type PlaybackState = {
  selectedSessionId: string | null;
  workspaceLoading: boolean;
  settingsOpen: boolean;
  navOpen: boolean;
  view: View;
  recordingMode: RecordingMode;
  // Used when the API offers both recorders; otherwise the one it offers records.
  recorderKind: RecorderKind;
  noteMode: NoteMode;
  chatOpen: boolean;
  selection: Selection | null;
  focusMaterialId: string | null;
  question: string;
  busy: string;
  error: string;
  useWeb: boolean;
  textDialog: TextDialogState | null;
  textDialogError: string;
  // Which rerun the dialog offers: the whole session (ASR and notes) or the notes only.
  rerunDialog: "session" | "notes" | null;
  speakerDialog: { sessionId: string; speaker: SpeakerLabel } | null;
};

export const usePlaybackStore = create<PlaybackState>(() => ({
  selectedSessionId: null,
  workspaceLoading: false,
  settingsOpen: false,
  navOpen: false,
  view: "transcript",
  recordingMode: "microphone",
  recorderKind: "server",
  noteMode: "preview",
  chatOpen: false,
  selection: null,
  focusMaterialId: null,
  question: "",
  busy: "",
  error: "",
  useWeb: false,
  textDialog: null,
  textDialogError: "",
  rerunDialog: null,
  speakerDialog: null,
}));

// Keep each field subscription narrow while retaining React's functional setter shape.
export function usePlaybackField<K extends keyof PlaybackState>(
  key: K,
): [PlaybackState[K], Dispatch<SetStateAction<PlaybackState[K]>>] {
  const value = usePlaybackStore((state) => state[key]);
  const update: Dispatch<SetStateAction<PlaybackState[K]>> = useCallback(
    (next) => {
      usePlaybackStore.setState((state) => ({
        [key]:
          typeof next === "function"
            ? (next as (value: PlaybackState[K]) => PlaybackState[K])(
                state[key],
              )
            : next,
      }));
    },
    [key],
  );
  return [value, update];
}

export function showError(error: unknown) {
  usePlaybackStore.setState({
    error: error instanceof Error ? error.message : String(error),
  });
}

// A user action: buttons that check `busy` stay disabled until it finishes; failures show as the page error.
export async function runAction(name: string, work: () => Promise<void>) {
  usePlaybackStore.setState({ busy: name, error: "" });
  try {
    await work();
  } catch (error) {
    showError(error);
  } finally {
    usePlaybackStore.setState({ busy: "" });
  }
}
