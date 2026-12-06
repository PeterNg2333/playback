import { useQuery } from "@tanstack/react-query";
import { ActivitySchema, type Activity } from "../../lib/backend/schemas";
import { api } from "../../lib/backend/client";
import { poll } from "../../lib/queryClient";

const ACTIVITY_POLL_MS = 700;
const ACTIVITY_TIMEOUT_MS = 30_000;
const noActivity: Activity[] = [];
const notesActivity = ActivitySchema.omit({ promptText: true })
  .array()
  .max(100);

// The session's recent AI executions, polled while the backend records them.
export function useActivity(
  sessionId?: string,
  enabled = false,
): { items: Activity[]; error?: string } {
  const { data, error } = useQuery({
    queryKey: ["activity", sessionId],
    queryFn: ({ signal }) =>
      api.get(
        `/sessions/${sessionId}/activity?includePrompt=false`,
        notesActivity,
        {
          signal: AbortSignal.any([
            signal,
            AbortSignal.timeout(ACTIVITY_TIMEOUT_MS),
          ]),
        },
      ),
    enabled: !!sessionId && enabled,
    ...poll(ACTIVITY_POLL_MS),
  });
  if (!sessionId || !enabled) return { items: noActivity };
  return { items: data ?? noActivity, error: error?.message };
}
