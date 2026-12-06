import { QueryClientProvider } from "@tanstack/react-query";
import { lazy, Suspense } from "react";
import { createRoot } from "react-dom/client";
import "./styles/app.css";
import { queryClient } from "./lib/queryClient";
import { ReleaseNotesPage } from "./pages/ReleaseNotesPage";
import { watchUsageLimit } from "./features/usage/usageLimit";

const PlaybackPage = lazy(async () => {
  const { PlaybackPage } = await import("./pages/PlaybackPage");
  return { default: PlaybackPage };
});

const root = createRoot(document.getElementById("root")!);

if (["/releases", "/releases/"].includes(window.location.pathname)) {
  document.title = "Release notes · Playback";
  root.render(<ReleaseNotesPage />);
} else {
  watchUsageLimit();
  root.render(
    <QueryClientProvider client={queryClient}>
      <Suspense
        fallback={
          <p className="p-5 text-sm text-muted" role="status">
            Loading workspace…
          </p>
        }
      >
        <PlaybackPage />
      </Suspense>
    </QueryClientProvider>,
  );
}
