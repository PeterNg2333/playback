import { useState } from "react";
import { DialogActions, DialogButton } from "../../../components/Dialog";
import { ModalDialog } from "../../../components/ModalDialog";
import { editSpeaker, type SpeakerLabel } from "../../../lib/backend/speakers";
import { usePlaybackField } from "../../../lib/store";

const EditSpeakerForm = ({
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
  const remembered = !!speaker.profileId && speaker.suggestedHere !== false;

  return (
    <ModalDialog title="Edit speaker" onClose={close}>
      <form
        className="grid gap-3 p-5"
        onSubmit={async (event) => {
          event.preventDefault();
          // Saving a name sets it for this session only; an unchanged one keeps following the remembered speaker.
          if (name.trim() === speaker.name && !profileId && !remember)
            return close();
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
        {speaker.canRemember && !remembered && !profileId && (
          <label className="flex items-center gap-2 text-sm">
            <input
              type="checkbox"
              checked={remember}
              onChange={(event) => setRemember(event.target.checked)}
            />
            {speaker.profileId
              ? "Also suggest this voice here"
              : "Remember this voice for future meetings"}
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

// Opened from a speaker label. The page holds it, so a transcript row may change or scroll away while it is open.
const EditSpeakerDialog = () => {
  const [editing, setEditing] = usePlaybackField("speakerDialog");
  return (
    editing && (
      <EditSpeakerForm
        key={editing.speaker.id}
        sessionId={editing.sessionId}
        speaker={editing.speaker}
        close={() => setEditing(null)}
      />
    )
  );
};

export { EditSpeakerDialog };
