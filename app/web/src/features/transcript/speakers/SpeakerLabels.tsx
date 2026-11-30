import { speakerIdsInRange, useSpeakers } from "../../../lib/backend/speakers";
import { usePlaybackStore } from "../../../lib/store";

const badge =
  "rounded-full bg-accent-soft px-2 py-0.5 text-[11px] font-semibold text-accent";

const SpeakerLabels = ({
  sessionId,
  sourceId,
  startMs,
  endMs,
  enabled,
  live = false,
}: {
  sessionId: string;
  sourceId: string;
  startMs: number;
  endMs: number;
  enabled: boolean;
  live?: boolean;
}) => {
  const { data } = useSpeakers(sessionId, enabled);
  if (!data) return null;
  const ids = speakerIdsInRange(data.windows, sourceId, startMs, endMs);
  const speakers = data.speakers.filter((speaker) => ids.has(speaker.id));
  return (
    <>
      {speakers.map((speaker) =>
        live ? (
          <span key={speaker.id} className={badge} data-testid="speaker-label">
            {speaker.name}
          </span>
        ) : (
          <button
            type="button"
            key={speaker.id}
            onClick={() =>
              usePlaybackStore.setState({
                speakerDialog: { sessionId, speaker },
              })
            }
            className={badge}
            data-testid="speaker-label"
            title="Edit speaker name"
          >
            {speaker.name}
          </button>
        ),
      )}
      {speakers.length === 0 && ids.has(null) && (
        <span className="text-muted">Unconfirmed speaker</span>
      )}
    </>
  );
};

export { SpeakerLabels };
