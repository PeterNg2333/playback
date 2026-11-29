import { useState } from "react";
import { DialogActions, DialogButton } from "../../../components/Dialog";
import { ModalDialog } from "../../../components/ModalDialog";
import {
  editSpeaker,
  speakerIdsInRange,
  useSpeakers,
  type SpeakerLabel,
} from "../../../lib/backend/speakers";

const badge =
  "rounded-full bg-accent-soft px-2 py-0.5 text-[11px] font-semibold text-accent";

const EditSpeaker = ({
  sessionId,
  speaker,
  close,
}: {
  sessionId: string;
  speaker: SpeakerLabel;
  close: () => void;
}) => {
  const [name, setName] = useState(speaker.name);
  const [profileId, setProfileId] = useState("");
  const [remember, setRemember] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();

  return (
    <ModalDialog title="Edit speaker" onClose={close}>
      <form
        className="grid gap-3 p-5"
        onSubmit={async (event) => {
          event.preventDefault();
          setBusy(true);
          setError(undefined);
          try {
            await editSpeaker(sessionId, speaker.id, {
              name,
              profileId: profileId || undefined,
              remember,
            });
            close();
          } catch (failure) {
            setError(
              failure instanceof Error
                ? failure.message
                : "Could not save the speaker",
            );
          } finally {
            setBusy(false);
          }
        }}
      >
        {speaker.candidates.length > 0 && (
          <label className="grid gap-1 text-sm">
            Match to a remembered speaker
            <select
              className="rounded border border-line p-2"
              value={profileId}
              onChange={(event) => {
                setProfileId(event.target.value);
                const match = speaker.candidates.find(
                  (candidate) => candidate.id === event.target.value,
                );
                if (match) setName(match.name);
              }}
            >
              <option value="">Choose a suggested match</option>
              {speaker.candidates.map((candidate) => (
                <option key={candidate.id} value={candidate.id}>
                  {candidate.name}
                </option>
              ))}
            </select>
          </label>
        )}
        <label className="grid gap-1 text-sm">
          Name
          <input
            className="rounded border border-line p-2"
            maxLength={80}
            required
            value={name}
            onChange={(event) => setName(event.target.value)}
          />
        </label>
        {speaker.canRemember && !speaker.profileId && !profileId && (
          <label className="flex items-center gap-2 text-sm">
            <input
              type="checkbox"
              checked={remember}
              onChange={(event) => setRemember(event.target.checked)}
            />
            Remember this voice for future meetings
          </label>
        )}
        {error && (
          <p className="text-sm text-red-700" role="alert">
            {error}
          </p>
        )}
        <DialogActions>
          <DialogButton type="button" onClick={close}>
            Cancel
          </DialogButton>
          <DialogButton type="submit" disabled={busy || !name.trim()}>
            Save
          </DialogButton>
        </DialogActions>
      </form>
    </ModalDialog>
  );
};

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
  const [editing, setEditing] = useState<SpeakerLabel>();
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
            onClick={() => setEditing(speaker)}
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
      {editing && (
        <EditSpeaker
          sessionId={sessionId}
          speaker={editing}
          close={() => setEditing(undefined)}
        />
      )}
    </>
  );
};

export { SpeakerLabels };
