import { useId, useRef, useState, type ReactNode } from "react";

type Tab = { id: string; label: string; content: ReactNode };

const Tabs = ({ tabs }: { tabs: Tab[] }) => {
  const id = useId();
  const list = useRef<HTMLDivElement>(null);
  const [active, setActive] = useState(0);
  const current = tabs[active];

  return (
    <div className="grid min-h-56 grid-cols-[6.5rem_minmax(0,1fr)] sm:grid-cols-[10rem_minmax(0,1fr)]">
      <div
        ref={list}
        role="tablist"
        aria-label="Settings sections"
        aria-orientation="vertical"
        className="flex flex-col gap-1 border-r border-line bg-accent-soft/25 p-2 sm:p-3"
      >
        {tabs.map((tab, index) => (
          <button
            type="button"
            key={tab.id}
            id={`${id}-${tab.id}-tab`}
            role="tab"
            aria-selected={index === active}
            aria-controls={`${id}-${tab.id}-panel`}
            tabIndex={index === active ? 0 : -1}
            onClick={() => setActive(index)}
            onKeyDown={(event) => {
              const next =
                event.key === "ArrowDown"
                  ? (index + 1) % tabs.length
                  : event.key === "ArrowUp"
                    ? (index + tabs.length - 1) % tabs.length
                    : event.key === "Home"
                      ? 0
                      : event.key === "End"
                        ? tabs.length - 1
                        : null;
              if (next === null) return;
              event.preventDefault();
              setActive(next);
              list.current
                ?.querySelectorAll<HTMLButtonElement>("[role=tab]")
                [next]?.focus();
            }}
            className="rounded-md px-2 py-2 text-left text-xs font-semibold text-muted hover:bg-accent-soft aria-selected:bg-accent-soft aria-selected:text-accent sm:px-3"
          >
            {tab.label}
          </button>
        ))}
      </div>
      {current && (
        <div
          key={current.id}
          id={`${id}-${current.id}-panel`}
          role="tabpanel"
          aria-labelledby={`${id}-${current.id}-tab`}
          tabIndex={0}
          className="min-w-0 p-4 sm:p-5"
        >
          {current.content}
        </div>
      )}
    </div>
  );
};

export { Tabs };
export type { Tab };
