import clsx from "clsx";
import { useId, useLayoutEffect, useRef, type ReactNode } from "react";
import { Dialog } from "./Dialog";

const ModalDialog = ({
  title,
  children,
  footer,
  className,
  onClose,
}: {
  title: string;
  children?: ReactNode;
  footer?: ReactNode;
  className?: string;
  onClose: () => void;
}) => {
  const titleId = useId();
  const ref = useRef<HTMLDialogElement>(null);
  useLayoutEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;
    dialog.showModal();
    return () => dialog.close();
  }, []);

  return (
    <Dialog
      ref={ref}
      aria-labelledby={titleId}
      className={clsx("max-h-[calc(100dvh-2rem)]", className)}
      onClose={(event) => {
        if (!event.currentTarget.open) onClose();
      }}
    >
      <div className="flex max-h-[calc(100dvh-2rem-2px)] min-w-0 flex-col">
        <header className="flex shrink-0 items-center justify-between gap-3 border-b border-line px-5 py-3">
          <h2
            id={titleId}
            className="min-w-0 truncate text-base font-bold"
            title={title}
          >
            {title}
          </h2>
          <button
            type="button"
            aria-label="Close dialog"
            onClick={() => ref.current?.close()}
            className="grid size-8 flex-none place-items-center rounded-md text-xl leading-none text-muted hover:bg-accent-soft hover:text-accent"
          >
            ×
          </button>
        </header>
        <div className="min-h-0 overflow-y-auto">{children}</div>
        {footer && (
          <footer className="shrink-0 border-t border-line px-5 py-3">
            {footer}
          </footer>
        )}
      </div>
    </Dialog>
  );
};

export { ModalDialog };
