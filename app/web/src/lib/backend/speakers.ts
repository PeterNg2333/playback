import { useQuery } from "@tanstack/react-query";
import { useEffect } from "react";
import { z } from "zod";
import { queryClient } from "../queryClient";
import { api, ApiError } from "./client";

const SpeakerLabel = z.object({
  id: z.string(),
  name: z.string(),
  profileId: z.string().nullish(),
  canRemember: z.boolean(),
  candidates: z.array(
    z.object({ id: z.string(), name: z.string(), score: z.number() }),
  ),
  // An API from before voices belonged to the account links only voices of the session's group.
  suggestedHere: z.boolean().optional(),
});
// A remembered voice and the groups (or "ungrouped") whose meetings suggest it.
const Voice = z.object({
  id: z.string(),
  name: z.string(),
  groupIds: z.array(z.string()),
  canMatch: z.boolean(),
});
const Voices = z.array(Voice);
const SpeakerWindow = z.object({
  id: z.string(),
  sourceId: z.string(),
  endSample: z.number(),
  turns: z.array(
    z.object({
      speakerId: z.string().nullish(),
      startMs: z.number(),
      endMs: z.number(),
    }),
  ),
});
const SpeakerSnapshot = z.object({
  enabled: z.boolean(),
  speakers: z.array(SpeakerLabel),
  windows: z.array(SpeakerWindow),
});
const SpeakerMessage = z.object({
  through: z.number(),
  window: SpeakerWindow.nullish(),
  speakers: z.array(SpeakerLabel).nullish(),
});

type SpeakerLabel = z.infer<typeof SpeakerLabel>;
type Voice = z.infer<typeof Voice>;
type SpeakerSnapshot = z.infer<typeof SpeakerSnapshot>;
type SpeakerMessage = z.infer<typeof SpeakerMessage>;
const speakerKey = (id: string) => ["speakers", id] as const;
const voicesKey = ["voices"] as const;
const UNGROUPED = "ungrouped";
const useVoices = () =>
  useQuery({
    queryKey: voicesKey,
    queryFn: () => api.get("/speakers", Voices),
  });

const updateVoice = async (
  id: string,
  edit: { name?: string; groupIds?: string[] },
) => {
  const voices = await api.put(`/speakers/${id}`, edit, Voices);
  queryClient.setQueryData(voicesKey, voices);
  void queryClient.invalidateQueries({ queryKey: ["speakers"] });
};

const deleteVoice = async (id: string) => {
  await api.delete(`/speakers/${id}`);
  void queryClient.invalidateQueries({ queryKey: ["speakers"] });
  await queryClient.invalidateQueries({ queryKey: voicesKey });
};
const loadSpeakers = (id: string, after = 0) =>
  api.get(`/sessions/${id}/speakers?after=${after}`, SpeakerSnapshot);
const speakerEnabled = (id: string) =>
  api.get(
    `/sessions/${id}/speakers/status`,
    z.object({ enabled: z.boolean() }),
  );

const useSpeakers = (id: string, enabled: boolean) =>
  useQuery({
    queryKey: speakerKey(id),
    queryFn: () => loadSpeakers(id),
    enabled,
    staleTime: 30_000,
  });

// Reads the windows saved after a sample and adds them to those already shown, so labels that arrive meanwhile stay.
const refreshSpeakers = async (id: string, after = 0) => {
  const update = await loadSpeakers(id, after);
  queryClient.setQueryData<SpeakerSnapshot>(speakerKey(id), (previous) => {
    if (!previous) return update;
    const known = new Set(previous.windows.map((item) => item.id));
    const named = new Set(update.speakers.map((item) => item.id));
    return {
      enabled: update.enabled,
      speakers: [
        ...update.speakers,
        ...previous.speakers.filter((item) => !named.has(item.id)),
      ],
      windows: [
        ...previous.windows,
        ...update.windows.filter((item) => !known.has(item.id)),
      ].sort((left, right) => left.endSample - right.endSample),
    };
  });
  return update.enabled;
};

// While the API's Windows recorder runs. One answer is enough when speaker tracking is off or the API does not have it.
const useNativeSpeakerUpdates = (id: string, enabled: boolean) => {
  useEffect(() => {
    if (!enabled) return;
    const stop = () => window.clearInterval(timer);
    const timer = window.setInterval(() => {
      void queryClient
        .fetchQuery({
          queryKey: ["speaker-refresh", id],
          queryFn: () => {
            const current = queryClient.getQueryData<SpeakerSnapshot>(
              speakerKey(id),
            );
            const latest =
              current?.windows.reduce(
                (end, item) => Math.max(end, item.endSample),
                0,
              ) ?? 0;
            return refreshSpeakers(id, Math.max(0, latest - 32000));
          },
        })
        .then((tracking) => {
          if (!tracking) stop();
        })
        .catch((error) => {
          if (error instanceof ApiError && error.status === 404) stop();
        });
    }, 1000);
    return () => {
      stop();
      void queryClient.invalidateQueries({ queryKey: speakerKey(id) });
    };
  }, [id, enabled]);
};

const acceptSpeakerMessage = (id: string, message: SpeakerMessage) => {
  const { window, speakers } = message;
  if (!window && !speakers) return;
  queryClient.setQueryData<SpeakerSnapshot>(speakerKey(id), (previous) => {
    let windows = previous?.windows ?? [];
    if (window) {
      let index = windows.length;
      while (index > 0 && windows[index - 1].endSample > window.endSample)
        index--;
      if (!windows.some((item) => item.id === window.id))
        windows = [...windows.slice(0, index), window, ...windows.slice(index)];
    }
    const labels = previous?.speakers ?? [];
    return {
      enabled: true,
      speakers: speakers
        ? [
            ...labels,
            ...speakers.filter((s) => !labels.some((p) => p.id === s.id)),
          ]
        : labels,
      windows,
    };
  });
};

const editSpeaker = async (
  sessionId: string,
  id: string,
  edit: { name: string; profileId?: string; remember: boolean },
) => {
  const speakers = await api.put(
    `/sessions/${sessionId}/speakers/${id}`,
    edit,
    z.array(SpeakerLabel),
  );
  queryClient.setQueryData<SpeakerSnapshot>(
    speakerKey(sessionId),
    (previous) => previous && { ...previous, speakers },
  );
  if (edit.remember || edit.profileId)
    void queryClient.invalidateQueries({ queryKey: voicesKey });
};

const speakerIdsInRange = (
  windows: SpeakerSnapshot["windows"],
  sourceId: string,
  startMs: number,
  endMs: number,
) => {
  let start = 0;
  let end = windows.length;
  while (start < end) {
    const middle = (start + end) >>> 1;
    if (windows[middle].endSample <= startMs * 16) start = middle + 1;
    else end = middle;
  }
  const ids = new Set<string | null>();
  for (let index = start; index < windows.length; index++) {
    const window = windows[index];
    if (window.endSample > (endMs + 500) * 16) break;
    if (window.sourceId !== sourceId) continue;
    for (const turn of window.turns)
      if (turn.startMs < endMs && turn.endMs > startMs)
        ids.add(turn.speakerId ?? null);
  }
  return ids;
};

export {
  SpeakerMessage,
  UNGROUPED,
  acceptSpeakerMessage,
  deleteVoice,
  editSpeaker,
  refreshSpeakers,
  speakerEnabled,
  speakerIdsInRange,
  speakerKey,
  useNativeSpeakerUpdates,
  updateVoice,
  useSpeakers,
  useVoices,
};
export type { SpeakerLabel, Voice };
