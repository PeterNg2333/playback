import { useState } from "react";
import { DialogButton } from "../../../components/Dialog";
import {
  deleteVoice,
  updateVoice,
  useVoices,
  type Voice,
} from "../../../lib/backend/speakers";

// A group, or the sessions without one, where a remembered voice can be suggested.
type Place = { id: string; name: string };

const VoiceRow = ({
  voice,
  places,
  canDelete,
}: {
  voice: Voice;
  places: Place[];
  canDelete: boolean;
}) => {
  const [mode, setMode] = useState<"view" | "rename" | "delete">("view");
  const [name, setName] = useState(voice.name);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const save = async (work: () => Promise<void>) => {
    setBusy(true);
    setError(null);
    try {
      await work();
      setMode("view");
    } catch (failure) {
      setError(
        failure instanceof Error
          ? failure.message
          : "Could not save the speaker",
      );
    } finally {
      setBusy(false);
    }
  };
  const button =
    "rounded-md px-2 py-1.5 text-xs font-semibold text-accent hover:bg-accent-soft disabled:opacity-55";

  return (
    <li
      className="grid grid-cols-[minmax(0,1fr)] gap-1.5 py-2.5 first:pt-0"
      data-testid="voice"
    >
      {mode === "rename" ? (
        <form
          className="flex flex-wrap items-end gap-2"
          onSubmit={(event) => {
            event.preventDefault();
            void save(() => updateVoice(voice.id, { name }));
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
            onClick={() => setMode("view")}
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
        </form>
      ) : (
        <div className="flex items-center gap-1">
          <span
            className="min-w-0 flex-1 truncate text-sm"
            title={
              voice.canMatch
                ? voice.name
                : `${voice.name}: no voice sample left to match`
            }
          >
            {voice.name}
          </span>
          <button
            type="button"
            disabled={busy}
            aria-label={`Rename ${voice.name}`}
            className={button}
            onClick={() => {
              setName(voice.name);
              setError(null);
              setMode("rename");
            }}
          >
            Rename
          </button>
          {canDelete && (
            <button
              type="button"
              disabled={busy}
              aria-label={`Delete ${voice.name}`}
              className={button}
              onClick={() => {
                setError(null);
                setMode("delete");
              }}
            >
              Delete
            </button>
          )}
        </div>
      )}
      {mode === "delete" && (
        <div className="flex flex-wrap items-center justify-end gap-2 text-xs">
          <span className="w-full">
            Forget this voice? Meetings keep the names they show.
          </span>
          <DialogButton
            className="text-xs"
            type="button"
            disabled={busy}
            onClick={() => setMode("view")}
          >
            Cancel
          </DialogButton>
          <DialogButton
            className="text-xs"
            variant="danger"
            type="button"
            disabled={busy}
            onClick={() => void save(() => deleteVoice(voice.id))}
          >
            Forget voice
          </DialogButton>
        </div>
      )}
      <div className="flex flex-wrap gap-x-4 gap-y-1">
        {places.map((place) => (
          <label
            key={place.id}
            className="flex min-w-0 items-center gap-1.5 text-xs text-muted"
          >
            <input
              type="checkbox"
              aria-label={`Suggest ${voice.name} in ${place.name}`}
              checked={voice.groupIds.includes(place.id)}
              disabled={busy}
              onChange={(event) => {
                const groupIds = event.target.checked
                  ? [...voice.groupIds, place.id]
                  : voice.groupIds.filter((id) => id !== place.id);
                void save(() => updateVoice(voice.id, { groupIds }));
              }}
            />
            <span className="truncate">{place.name}</span>
          </label>
        ))}
      </div>
      {error && (
        <p role="alert" className="text-sm text-red-700">
          {error}
        </p>
      )}
    </li>
  );
};

// The account's remembered voices, and in which of these places meetings suggest each one.
const Voices = ({
  places,
  canDelete = false,
}: {
  places: Place[];
  canDelete?: boolean;
}) => {
  const { data, isPending, error } = useVoices();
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
  if (!data.length)
    return (
      <p className="text-sm text-muted">
        No remembered speakers yet. Open a speaker label in a meeting to
        remember its voice.
      </p>
    );
  return (
    <>
      <p className="mb-3 text-xs text-muted">
        Ticked: meetings there suggest this speaker. Names already linked stay.
      </p>
      <ul className="divide-y divide-line">
        {data.map((voice) => (
          <VoiceRow
            key={voice.id}
            voice={voice}
            places={places}
            canDelete={canDelete}
          />
        ))}
      </ul>
    </>
  );
};

export { Voices };
