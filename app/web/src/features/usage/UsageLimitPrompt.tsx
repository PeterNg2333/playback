import { useEffect, useRef } from "react";
import { Dialog, DialogActions, DialogButton } from "../../components/Dialog";
import { keepUsing, useUsageLimit } from "./usageLimit";

// Asks whether someone is still using the app after a long stretch, and shows the
// paused bar once automatic updates have stopped. Timing lives in usageLimit.ts.
export function UsageLimitPrompt() {
  const phase = useUsageLimit((state) => state.phase);
  const dialog = useRef<HTMLDialogElement>(null);

  useEffect(() => {
    if (phase === "asking" && !dialog.current?.open)
      dialog.current?.showModal();
    else if (phase !== "asking" && dialog.current?.open) dialog.current.close();
  }, [phase]);

  return (
    <>
      <Dialog
        ref={dialog}
        // Escape does not count as an answer; only the button does.
        onCancel={(event) => event.preventDefault()}
        aria-labelledby="usage-limit-title"
      >
        <div className="grid gap-3 p-5.5">
          <h2 id="usage-limit-title" className="text-[17px] font-[750]">
            仲用緊？繼續會產生雲端費用
          </h2>
          <DialogActions>
            <DialogButton variant="primary" type="button" onClick={keepUsing}>
              繼續使用
            </DialogButton>
          </DialogActions>
        </div>
      </Dialog>
      {phase === "paused" && (
        <div
          role="status"
          className="fixed top-3 left-1/2 z-50 flex w-[min(460px,calc(100vw-32px))] -translate-x-1/2 items-center justify-between gap-3 rounded-xl border border-line bg-surface px-4 py-3 text-ink shadow-[0_12px_40px_#25243c35]"
        >
          <span className="text-[13px] font-bold">
            已暫停自動更新以節省費用
          </span>
          <DialogButton variant="primary" type="button" onClick={keepUsing}>
            恢復
          </DialogButton>
        </div>
      )}
    </>
  );
}
