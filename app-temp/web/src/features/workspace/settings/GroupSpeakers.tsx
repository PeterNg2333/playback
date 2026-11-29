import { useState } from "react";
import { DialogButton } from "../../../components/Dialog";
import {
  renameGroupSpeaker,
  useGroupSpeakers,
} from "../../../lib/backend/speakers";

const GroupSpeakers = ({ groupId }: { groupId: string }) => {
  const { data, isPending, error } = useGroupSpeakers(groupId);
  const [editing, setEditing] = useState<string | null>(null);
  const [name, setName] = useState("");
  const [busy, setBusy] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);

  if (isPending)
    return (
      <p role="status" className="text-sm text-muted">
        Loading speakers…
      </p>
    );
  if (error)
    return (
      <p role="alert" className="text-sm text-red-700">
        {error.message}
      </p>
    );
  if (!data?.length)
    return (
      <p className="text-sm text-muted">
        No remembered speakers in this group yet.
      </p>
    );

  return (
    <ul className="divide-y divide-line">
      {data.map((speaker) => (
        <li key={speaker.id} className="py-2 first:pt-0">
          {editing === speaker.id ? (
            <form
              className="flex flex-wrap items-end gap-2"
              onSubmit={async (event) => {
                event.preventDefault();
                setBusy(true);
                setSaveError(null);
                try {
                  await renameGroupSpeaker(groupId, speaker.id, name);
                  setEditing(null);
                } catch (failure) {
                  setSaveError(
                    failure instanceof Error
                      ? failure.message
                      : "Could not rename the speaker",
                  );
                } finally {
                  setBusy(false);
                }
              }}
            >
              <label className="grid min-w-0 flex-1 gap-1 text-xs font-semibold">
                Name
                <input
                  className="min-w-0 rounded-md border border-line p-2 text-sm font-normal"
                  value={name}
                  onChange={(event) => setName(event.target.value)}
                  maxLength={80}
                  required
                  autoFocus
                />
              </label>
              <DialogButton
                className="text-xs"
                type="button"
                disabled={busy}
                onClick={() => setEditing(null)}
              >
                Cancel
              </DialogButton>
              <DialogButton
                className="text-xs"
                variant="primary"
                type="submit"
                disabled={busy || !name.trim()}
              >
                Save
              </DialogButton>
              {saveError && (
                <p role="alert" className="w-full text-sm text-red-700">
                  {saveError}
                </p>
              )}
            </form>
          ) : (
            <div className="flex items-center justify-between gap-2">
              <span className="min-w-0 truncate text-sm" title={speaker.name}>
                {speaker.name}
              </span>
              <button
                type="button"
                disabled={busy}
                aria-label={`Rename ${speaker.name}`}
                className="rounded-md px-2 py-1.5 text-xs font-semibold text-accent hover:bg-accent-soft"
                onClick={() => {
                  setEditing(speaker.id);
                  setName(speaker.name);
                  setSaveError(null);
                }}
              >
                Rename
              </button>
            </div>
          )}
        </li>
      ))}
    </ul>
  );
};

export { GroupSpeakers };
