import { useQuery } from "@tanstack/react-query";
import { useEffect } from "react";
import { z } from "zod";
import { queryClient } from "../queryClient";
import { api } from "./client";

const SpeakerLabel = z.object({
  id: z.string(),
  name: z.string(),
  profileId: z.string().nullish(),
  canRemember: z.boolean(),
  candidates: z.array(
    z.object({ id: z.string(), name: z.string(), score: z.number() }),
  ),
});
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
type SpeakerSnapshot = z.infer<typeof SpeakerSnapshot>;
type SpeakerMessage = z.infer<typeof SpeakerMessage>;
const speakerKey = (id: string) => ["speakers", id] as const;
const groupSpeakerKey = (id: string) => ["group-speakers", id] as const;
const GroupSpeakers = z.array(z.object({ id: z.string(), name: z.string() }));
const useGroupSpeakers = (id: string) =>
  useQuery({
    queryKey: groupSpeakerKey(id),
    queryFn: () => api.get(`/groups/${id}/speakers`, GroupSpeakers),
  });

const renameGroupSpeaker = async (
  groupId: string,
  id: string,
  name: string,
) => {
  const speakers = await api.put(
    `/groups/${groupId}/speakers/${id}`,
    { name },
    GroupSpeakers,
  );
  queryClient.setQueryData(groupSpeakerKey(groupId), speakers);
  void queryClient.invalidateQueries({ queryKey: ["speakers"] });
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

const useNativeSpeakerUpdates = (id: string, enabled: boolean) => {
  useEffect(() => {
    if (!enabled) return;
    const timer = window.setInterval(() => {
      void queryClient
        .fetchQuery({
          queryKey: ["speaker-refresh", id],
          queryFn: async () => {
            const current = queryClient.getQueryData<SpeakerSnapshot>(
              speakerKey(id),
            );
            const latest =
              current?.windows.reduce(
                (end, item) => Math.max(end, item.endSample),
                0,
              ) ?? 0;
            const update = await loadSpeakers(id, Math.max(0, latest - 32000));
            queryClient.setQueryData<SpeakerSnapshot>(
              speakerKey(id),
              (previous) => {
                if (!previous) return update;
                const known = new Set(previous.windows.map((item) => item.id));
                const windows = [
                  ...previous.windows,
                  ...update.windows.filter((item) => !known.has(item.id)),
                ].sort((left, right) => left.endSample - right.endSample);
                return { ...update, windows };
              },
            );
            return null;
          },
        })
        .catch(() => undefined);
    }, 1000);
    return () => {
      window.clearInterval(timer);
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
    void queryClient.invalidateQueries({ queryKey: ["group-speakers"] });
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
  acceptSpeakerMessage,
  editSpeaker,
  renameGroupSpeaker,
  speakerEnabled,
  speakerIdsInRange,
  speakerKey,
  useGroupSpeakers,
  useNativeSpeakerUpdates,
  useSpeakers,
};
export type { SpeakerLabel };
