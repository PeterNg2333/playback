import { notifyManager, QueryClient } from "@tanstack/react-query";

// Deliver cache changes to React in the same task as the change. An optimistic update
// then reaches a controlled input, such as the translation checkbox, before the browser
// puts the input back to its previous value.
notifyManager.setScheduler(queueMicrotask);

// Server data is refreshed by fixed polls and after each write. A failed read is shown
// once to the user and is not retried behind their back. Polls run only while the
// page counts as focused: visible and not paused (features/usage/usageLimit.ts).
export const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: false,
      refetchOnWindowFocus: false,
      refetchOnReconnect: false,
      refetchIntervalInBackground: false,
    },
  },
});

// Options for a query re-read every `intervalMs` while the page is focused. Polls
// stop while the tab is hidden or updates are paused, and re-read once as soon as
// the page is focused again, even when the data is not stale.
export function poll(intervalMs: number) {
  return {
    refetchInterval: intervalMs,
    refetchOnWindowFocus: "always",
  } as const;
}
